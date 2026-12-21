using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Fields = System.Collections.Generic.Dictionary<string, object>;

namespace MonthKeys
{
    internal sealed class CalendarTools
    {
        private const string DayFormat = "yyyy-MM-dd";
        private const string TimeFormat = "yyyy-MM-dd'T'HH:mm";
        private const int PageSize = 100;
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private readonly CalendarStore store;

        public CalendarTools(CalendarStore store)
        {
            this.store = store;
        }

        private static readonly Fields ListFields = new Fields
        {
            { "date_from", new { type = "string", description = "首日 YYYY-MM-DD；默认本机今天。" } },
            { "date_to", new { type = "string", description = "末日（包含）；默认与首日相同。" } },
            { "query", new { type = "string", description = "可选，按标题或地点筛选。" } },
            { "include_details", new { type = "boolean", description = "仅在需要地点、提醒、备注时开启。默认 false。" } },
            { "offset", new { type = "integer", minimum = 0, description = "下一页使用 next_offset。" } }
        };

        private static readonly Fields AddFields = new Fields
        {
            { "title", new { type = "string", minLength = 1, maxLength = 140 } },
            { "start", new { type = "string", description = "本机当地时间 YYYY-MM-DDTHH:mm，或全天日期 YYYY-MM-DD。" } },
            { "end", new { type = "string", description = "和 start 同格式。全天末日包含在内。未知结束时间请省略，仅记录开始时刻。" } },
            { "category", new { type = "string", @enum = CalendarPalette.Categories,
                description = "event 蓝色预约/普通事件；exam_due 红色考试/截止日期；medical 绿色医疗（含医疗预约）；special 黄色特殊活动。省略时自动判断。" } },
            { "location", new { type = "string", maxLength = 250 } },
            { "notes", new { type = "string", maxLength = 5000 } },
            { "reminder_minutes", new { type = "integer", minimum = 0, maximum = 525600,
                description = "提前几分钟；0 表示开始时，省略表示不提醒。全天按当天 09:00 计算，仅应用运行时提醒。" } }
        };

        public static object[] Definitions()
        {
            return new object[]
            {
                new
                {
                    name = "list_events",
                    description = "查本机「日历」指定日期范围的日程、冲突和重复项，包含跨天事件。默认今天。返回本机日期与时区。",
                    inputSchema = new { type = "object", properties = ListFields, additionalProperties = false },
                    annotations = new { readOnlyHint = true, destructiveHint = false, openWorldHint = false }
                },
                new
                {
                    name = "add_event",
                    description = "把已确定且与用户有关的日程加入 Windows「日历」。先查重；相同开始时间和标题不会重复添加。仅本机，不发邀请，不改其他日历。",
                    inputSchema = new { type = "object", properties = AddFields, required = new[] { "title", "start" }, additionalProperties = false },
                    annotations = new { readOnlyHint = false, destructiveHint = false, idempotentHint = true, openWorldHint = false }
                }
            };
        }

        public object Call(string name, Fields values)
        {
            if (name != "list_events" && name != "add_event")
                throw new ArgumentException("未知工具。");
            Fields allowed = name == "list_events" ? ListFields : AddFields;
            foreach (string key in values.Keys)
                if (!allowed.ContainsKey(key))
                    throw new ArgumentException("未知字段：" + key);
            return name == "list_events" ? ListEvents(values) : AddEvent(values);
        }

        private static string Text(Fields values, string key, int max, bool required = false)
        {
            object value;
            if (!values.TryGetValue(key, out value))
            {
                if (required) throw new ArgumentException("缺少 " + key);
                return "";
            }
            var raw = value as string;
            if (raw == null || (required && string.IsNullOrWhiteSpace(raw)) || raw.Length > max)
                throw new ArgumentException(key + " 必须是有效文本，最多 " + max + " 个字符。");
            XmlConvert.VerifyXmlChars(raw);
            return raw.Trim();
        }

        private static int Number(Fields values, string key, int fallback, int maximum)
        {
            object raw;
            if (!values.TryGetValue(key, out raw))
                return fallback;
            if (!(raw is int) || (int)raw < 0 || (int)raw > maximum)
                throw new ArgumentException(key + " 必须是 0 至 " + maximum + " 的整数。");
            return (int)raw;
        }

        private static DateTime ParseDate(string text, bool allDay)
        {
            DateTime result;
            if (!DateTime.TryParseExact(text, allDay ? DayFormat : TimeFormat, Invariant, DateTimeStyles.None, out result))
                throw new ArgumentException("请填写有效的本地日期和时间，开始和结束格式须一致：YYYY-MM-DD 或 YYYY-MM-DDTHH:mm。");
            if (!allDay && TimeZoneInfo.Local.IsInvalidTime(result))
                throw new ArgumentException("本机时区夏令时切换时不存在这个时刻。");
            return result;
        }

        private static Fields Describe(CalendarEvent item, bool details)
        {
            string format = item.AllDay ? DayFormat : TimeFormat;
            var result = new Fields
            {
                { "id", item.Id.ToString("D") },
                { "title", item.Title },
                { "start", item.Start.ToString(format, Invariant) },
                { "end", item.StartOnly ? null : item.End.ToString(format, Invariant) },
                { "category", CalendarPalette.Categories[item.DisplayColor] },
                { "all_day", item.AllDay }
            };
            if (details)
            {
                result["location"] = item.Location;
                result["notes"] = item.Notes;
                result["reminder_minutes"] = item.ReminderMinutes < 0 ? (int?)null : item.ReminderMinutes;
            }
            return result;
        }

        private object ListEvents(Fields values)
        {
            string fromText = Text(values, "date_from", 10, values.ContainsKey("date_from"));
            string toText = Text(values, "date_to", 10, values.ContainsKey("date_to"));
            DateTime from = fromText == "" ? DateTime.Today : ParseDate(fromText, true);
            DateTime to = toText == "" ? from : ParseDate(toText, true);
            if (to < from)
                throw new ArgumentException("date_to 不能早于 date_from。");
            int offset = Number(values, "offset", 0, int.MaxValue);
            string query = Text(values, "query", 250);
            object detailOption;
            if (values.TryGetValue("include_details", out detailOption) && !(detailOption is bool))
                throw new ArgumentException("include_details 必须是布尔值。");
            bool details = true.Equals(detailOption);
            var matches = store.Read().Where(item =>
                item.Start.Date <= to && (item.AllDay ? item.End.Date >= from : item.End > from) &&
                (query == "" || item.Title.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                (item.Location ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0))
                .OrderBy(item => item.Start).ThenBy(item => item.Id).ToList();
            return new
            {
                local_today = DateTime.Today.ToString(DayFormat, Invariant),
                time_zone = TimeZoneInfo.Local.Id,
                date_from = from.ToString(DayFormat, Invariant),
                date_to = to.ToString(DayFormat, Invariant),
                total = matches.Count,
                next_offset = offset < matches.Count - PageSize ? offset + PageSize : (int?)null,
                events = matches.Skip(offset).Take(PageSize).Select(item => Describe(item, details)).ToArray()
            };
        }

        private static string TitleKey(string title)
        {
            return Regex.Replace(title.Normalize(NormalizationForm.FormKC), @"\s+", "").ToUpperInvariant();
        }

        private object AddEvent(Fields values)
        {
            string title = Text(values, "title", 140, true);
            string startText = Text(values, "start", 16, true);
            string endText = Text(values, "end", 16, values.ContainsKey("end"));
            string location = Text(values, "location", 250);
            string notes = Text(values, "notes", 5000);
            bool allDay = startText.Length == 10;
            DateTime start = ParseDate(startText, allDay);
            bool startOnly = !allDay && endText == "";
            DateTime end = endText == "" ? start : ParseDate(endText, allDay);
            if (startOnly)
                end = CalendarEvent.PointEnd(start);
            if (end < start || (!allDay && end == start))
                throw new ArgumentException("结束时间必须晚于开始时间，全天末日不能早于首日。");

            string category = Text(values, "category", 30, values.ContainsKey("category"));
            int color = category == "" ? CalendarPalette.Infer(title, location) : Array.IndexOf(CalendarPalette.Categories, category);
            if (color < 0)
                throw new ArgumentException("category 必须为 event、medical、exam_due 或 special。");
            var entry = new CalendarEvent
            {
                Id = Guid.NewGuid(), Title = title, Start = start, End = end, AllDay = allDay,
                StartOnly = startOnly, Location = location, Notes = notes, ColorIndex = color,
                Category = CalendarPalette.Categories[color],
                ReminderMinutes = Number(values, "reminder_minutes", -1, 525600)
            };

            string titleKey = TitleKey(title);
            CalendarEvent existing = null;
            store.Change(delegate(List<CalendarEvent> events)
            {
                existing = events.Find(item => item.Start == start && item.AllDay == allDay && TitleKey(item.Title) == titleKey);
                if (existing != null)
                    return false;
                events.Add(entry);
                return true;
            });
            return new
            {
                status = existing == null ? "created" : "already_exists",
                item = Describe(existing ?? entry, false)
            };
        }
    }
}
