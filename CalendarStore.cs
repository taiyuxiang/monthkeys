using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Serialization;

namespace MonthKeys
{
    internal static class CalendarPalette
    {
        public const int ExamDue = 0;
        public const int Regular = 1;
        public const int Special = 2;
        public const int Medical = 3;
        public static readonly string[] Colors = { "Red", "Blue", "Yellow", "Green" };
        public static readonly string[] Labels = { "考试 / 截止", "预约 / 事件", "特殊活动", "医疗" };
        public static readonly string[] Categories = { "exam_due", "event", "special", "medical" };

        private static readonly Regex Health = Keyword(
            @"医疗|医院|医生|看病|诊所|复诊|门诊|就诊|问诊|看牙|牙医|牙科|拔牙|洗牙|体检|手术|抽血|验血|化验|疫苗|眼科|复查|配药|心理咨询|理疗|核磁|超声检查|" +
            @"\b(health\s*(?:&|and)?\s*(?:wellness|cent(?:er|re)|care)|doctors?|dent(?:ist|al)|medical|clinic|hospital|physician|psychiatrist|healthcare|physiotherapy|physio|surgeon|surgery|optometr\w+|ophthalm\w+|dermatolog\w+|orthodont\w+|radiology|pharmacy|vaccin\w*|immunization|blood (?:work|test)|x-ray|mri|ultrasound|eye (?:exam|test)|counselling)\b");
        private static readonly Regex Deadline = Keyword(
            @"考试|测验|小测|月考|笔试|口试|期中|期末|补考|截止|到期|提交日期|交作业|交卷|" +
            @"(?<![a-z])(?:exams?|examination|quizzes|quiz|tests?|mid[ -]?terms?|finals?|due|deadlines?|ddl)(?![a-z])");
        private static readonly Regex SpecialEvent = Keyword(@"特殊活动|特别活动|\bspecial events?\b");

        private static Regex Keyword(string pattern)
        {
            return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        public static int Infer(string title, string location)
        {
            if (SpecialEvent.IsMatch(title))
                return Special;
            if (Health.IsMatch(title) || (!string.IsNullOrEmpty(location) && Health.IsMatch(location)))
                return Medical;
            return Deadline.IsMatch(title) ? ExamDue : Regular;
        }
    }

    public sealed class CalendarEvent
    {
        public CalendarEvent()
        {
            Title = "";
            Location = "";
            Notes = "";
            ReminderMinutes = -1;
        }

        public Guid Id { get; set; }
        public string Title { get; set; }
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public bool AllDay { get; set; }
        public bool StartOnly { get; set; }
        public string Location { get; set; }
        public string Notes { get; set; }
        public int ColorIndex { get; set; }
        public string Category { get; set; }
        public int ReminderMinutes { get; set; }
        public bool ReminderDelivered { get; set; }

        public bool ShouldSerializeStartOnly() { return StartOnly; }

        [XmlIgnore]
        public int DisplayColor
        {
            get
            {
                // Old color numbers had no fixed meaning. Derive the display category without
                // rewriting imported records. A category saved by the user always wins.
                int selected = Array.IndexOf(CalendarPalette.Categories, Category);
                return selected >= 0 ? selected : CalendarPalette.Infer(Title, Location);
            }
        }

        internal static DateTime PointEnd(DateTime start)
        {
            // Keep the existing nonempty interval on disk; no duration is shown or exported.
            return start == DateTime.MaxValue.Date.AddHours(23).AddMinutes(59)
                ? DateTime.MaxValue : start.AddMinutes(1);
        }

        internal bool IsOn(DateTime day)
        {
            if (day < Start.Date || day > End.Date)
                return false;

            // An all-day end date is inclusive; a timed event ending at midnight
            // does not occupy the following day.
            return AllDay || day < End.Date || End.TimeOfDay != TimeSpan.Zero;
        }

        internal string SlotLabel(DateTime day)
        {
            if (AllDay)
                return "全天";
            return day == Start.Date ? Start.ToString("HH:mm", CultureInfo.InvariantCulture) : "跨天";
        }

        internal DateTime ReminderAnchor
        {
            get { return AllDay ? Start.Date.AddHours(9) : Start; }
        }

        internal DateTime? ReminderAt
        {
            get
            {
                if (ReminderMinutes < 0)
                    return null;
                var lead = TimeSpan.FromMinutes(ReminderMinutes);
                return ReminderAnchor.Ticks < lead.Ticks ? DateTime.MinValue : ReminderAnchor - lead;
            }
        }

        internal static string ReminderLabel(int minutes)
        {
            if (minutes < 0)
                return "不提醒";
            if (minutes == 0)
                return "开始时";
            if (minutes == 60)
                return "提前 1 小时";
            if (minutes == 1440)
                return "提前 1 天";
            return "提前 " + minutes + " 分钟";
        }
    }

    public sealed class Memo
    {
        public Guid Id { get; set; }
        public string Title { get; set; }
        public string Body { get; set; }
        public bool Wide { get; set; }
    }

    internal sealed class CalendarStore
    {
        private static readonly XmlSerializer Serializer =
            new XmlSerializer(typeof(List<CalendarEvent>), new XmlRootAttribute("calendar"));
        private static readonly Lazy<XmlSerializer> MemoSerializer = new Lazy<XmlSerializer>(
            () => new XmlSerializer(typeof(List<Memo>), new XmlRootAttribute("notes")));

        private readonly string dataPath;
        private readonly string directory;
        private DateTime lastRead;

        public CalendarStore(string directory)
        {
            Directory.CreateDirectory(directory);
            this.directory = directory;
            dataPath = Path.Combine(directory, "events.xml");
        }

        public IDisposable OpenWindow()
        {
            try
            {
                return new FileStream(Path.Combine(directory, "window.lock"),
                    FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException error)
            {
                throw new IOException("无法打开日程目录。如果日历已经打开，请回到原窗口。", error);
            }
        }

        private FileStream OpenTransaction()
        {
            string lockPath = Path.Combine(directory, "calendar.lock");
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException error)
                {
                    int code = error.HResult & 0xffff;
                    if (code != 32 && code != 33)
                        throw;
                    if (attempt == 80)
                        throw new IOException("日历正忙。请稍后重试；若开着旧版日历，请先关闭旧版。", error);
                    Thread.Sleep(25);
                }
            }
        }

        public bool HasChanges { get { return File.GetLastWriteTimeUtc(dataPath) != lastRead; } }

        public List<CalendarEvent> Read()
        {
            return Change(null);
        }

        // Both the window and MCP instances apply a delta to the newest file under the same lock.
        public List<CalendarEvent> Change(Func<List<CalendarEvent>, bool> apply)
        {
            using (OpenTransaction())
            {
                List<CalendarEvent> events = ReadSnapshot<CalendarEvent>(dataPath, Serializer);
                ValidateEvents(events);
                if (apply != null && apply(events))
                    WriteSnapshot(dataPath, Serializer, events);
                lastRead = File.GetLastWriteTimeUtc(dataPath);
                return events;
            }
        }

        // The single desktop window owns notes. Calendar MCP calls never touch this file.
        public List<Memo> ReadNotes()
        {
            var notes = ReadSnapshot<Memo>(Path.Combine(directory, "notes.xml"), MemoSerializer.Value);
            var ids = new HashSet<Guid>();
            foreach (var note in notes)
                if (note == null || note.Id == Guid.Empty || !ids.Add(note.Id))
                    throw new InvalidDataException("便签数据无效，未覆盖原文件。");
            return notes;
        }

        public void SaveNotes(List<Memo> notes)
        {
            var settings = new XmlWriterSettings { Indent = true, NewLineHandling = NewLineHandling.Entitize };
            WriteSnapshot(Path.Combine(directory, "notes.xml"), MemoSerializer.Value, notes, settings);
        }

        private static List<T> ReadSnapshot<T>(string path, XmlSerializer serializer)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
                    return (List<T>)serializer.Deserialize(reader);
            }
            catch (FileNotFoundException) { return new List<T>(); }
        }

        private static void ValidateEvents(List<CalendarEvent> events)
        {
            var ids = new HashSet<Guid>();
            foreach (CalendarEvent item in events)
            {
                if (item == null || item.Id == Guid.Empty || !ids.Add(item.Id) ||
                    string.IsNullOrWhiteSpace(item.Title) ||
                    (item.AllDay ? item.End.Date < item.Start.Date : item.End <= item.Start))
                    throw new InvalidDataException("发现无法读取的事件。原日程文件没有被改动。");
            }
        }

        private static void WriteSnapshot(string path, XmlSerializer serializer, object records, XmlWriterSettings settings = null)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if (settings == null)
                        serializer.Serialize(stream, records);
                    else
                        using (var writer = XmlWriter.Create(stream, settings))
                            serializer.Serialize(writer, records);
                    stream.Flush(true);
                }

                if (File.Exists(path))
                    File.Replace(temporary, path, path + ".bak");
                else
                    File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    try { File.Delete(temporary); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

    }
}
