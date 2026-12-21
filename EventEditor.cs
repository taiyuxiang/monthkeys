using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace MonthKeys
{
    internal sealed class EventEditor
    {
        private readonly TextBox title;
        private readonly CheckBox allDay;
        private readonly DatePicker startDate;
        private readonly DatePicker endDate;
        private readonly TextBox startTime;
        private readonly TextBox endTime;
        private readonly TextBox location;
        private readonly TextBox notes;
        private readonly ComboBox reminder;
        private readonly TextBlock reminderHint;
        private readonly RadioButton[] colors;
        private bool categoryChosen;
        private readonly string originalDraft;
        private DateTime previousStartDate;

        public EventEditor(StackPanel body, CalendarEvent current, DateTime day)
        {
            title = Field(body, "标题", new TextBox { MaxLength = 140, Text = current == null ? "" : current.Title }, "EventTitle");
            allDay = new CheckBox
            {
                Content = "全天",
                Margin = new Thickness(0, 11, 0, 0),
                IsChecked = current == null || current.AllDay
            };
            AutomationProperties.SetAutomationId(allDay, "EventAllDay");
            body.Children.Add(allDay);

            previousStartDate = current == null ? day : current.Start.Date;
            startDate = MakeDate(previousStartDate, "StartDate");
            endDate = MakeDate(current == null ? day : current.End.Date, "EndDate");
            startTime = MakeTime(current == null || current.AllDay ? "09:00" : ClockText(current.Start), "StartTime", "开始时间");
            endTime = MakeTime(current == null || current.AllDay ? "10:00" : ClockText(current.End), "EndTime", "结束时间");
            if (current != null && current.StartOnly)
            {
                endDate.SelectedDate = current.Start.Date;
                endTime.Text = "";
            }
            endTime.ToolTip = "只记开始时间时，结束时间留空";
            AddDateRow(body, "开始", startDate, startTime);
            AddDateRow(body, "结束", endDate, endTime);

            location = Field(body, "地点", new TextBox { MaxLength = 250, Text = current == null ? "" : current.Location }, "EventLocation");
            reminder = Field(body, "提醒", new ComboBox(), "EventReminder");
            int savedReminder = current == null ? -1 : current.ReminderMinutes;
            foreach (int item in new[] { -1, 0, 5, 15, 30, 60, 1440 })
                AddReminderOption(item, savedReminder);
            if (reminder.SelectedItem == null)
                AddReminderOption(savedReminder, savedReminder);

            reminderHint = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 4, 0, 0) };
            reminderHint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            body.Children.Add(reminderHint);

            notes = Field(body, "备注", new TextBox
            {
                Text = current == null ? "" : current.Notes,
                MaxLength = 5000,
                Height = 84,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalContentAlignment = VerticalAlignment.Top,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            }, "EventNotes");

            var colorRow = Field(body, "类别", new UniformGrid { Columns = 2 }, "EventColors");
            colors = new RadioButton[CalendarPalette.Colors.Length];
            categoryChosen = current != null && current.Category != null;
            int selectedColor = current == null ? CalendarPalette.Regular : current.DisplayColor;
            foreach (int index in new[] { CalendarPalette.Regular, CalendarPalette.ExamDue, CalendarPalette.Medical, CalendarPalette.Special })
            {
                var color = new RadioButton
                {
                    GroupName = "EventColor",
                    Content = CalendarPalette.Labels[index],
                    Margin = new Thickness(0, 0, 5, 5),
                    IsChecked = index == selectedColor
                };
                color.SetResourceReference(FrameworkElement.StyleProperty, "ColorKey");
                color.SetResourceReference(Control.BackgroundProperty, CalendarPalette.Colors[index]);
                color.Click += delegate { categoryChosen = true; };
                AutomationProperties.SetAutomationId(color, "EventColor" + index);
                colors[index] = color;
                colorRow.Children.Add(color);
            }

            title.TextChanged += SuggestCategory;
            location.TextChanged += SuggestCategory;
            startDate.SelectedDateChanged += StartDateChanged;
            allDay.Checked += delegate { UpdateTimeFields(); };
            allDay.Unchecked += delegate { UpdateTimeFields(); };
            reminder.SelectionChanged += delegate { UpdateTimeFields(); };
            UpdateTimeFields();
            originalDraft = Draft();
        }

        public bool HasChanges { get { return !string.Equals(originalDraft, Draft(), StringComparison.Ordinal); } }
        public bool CalendarIsOpen { get { return startDate.IsDropDownOpen || endDate.IsDropDownOpen; } }

        public void FocusTitle()
        {
            title.Focus();
            title.SelectAll();
        }

        public bool TryRead(CalendarEvent current, out CalendarEvent item, out string error)
        {
            item = null;
            if (string.IsNullOrWhiteSpace(title.Text))
            {
                error = "请输入事件标题。";
                title.Focus();
                return false;
            }

            DateTime first;
            DateTime last;
            if (!DateTime.TryParse(startDate.Text, CultureInfo.CurrentCulture, DateTimeStyles.None, out first) ||
                !DateTime.TryParse(endDate.Text, CultureInfo.CurrentCulture, DateTimeStyles.None, out last))
            {
                error = "请输入有效的开始和结束日期，例如 2026/12/18。";
                return false;
            }

            first = first.Date;
            last = last.Date;
            bool wholeDay = allDay.IsChecked == true;
            bool startOnly = !wholeDay && string.IsNullOrWhiteSpace(endTime.Text);
            if (!wholeDay)
            {
                DateTime firstClock;
                DateTime lastClock = DateTime.MinValue;
                var clockFormats = new[] { "H:mm", "HH:mm" };
                if (!DateTime.TryParseExact(startTime.Text.Trim().Replace('：', ':'), clockFormats, CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out firstClock) ||
                    (!startOnly && !DateTime.TryParseExact(endTime.Text.Trim().Replace('：', ':'), clockFormats, CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out lastClock)))
                {
                    error = "请用 24 小时时间，例如 15:00。";
                    return false;
                }

                if (startOnly && first != last)
                {
                    error = "跨天事件需要结束时间。";
                    return false;
                }
                first = first.Add(firstClock.TimeOfDay);
                last = startOnly ? CalendarEvent.PointEnd(first) : last.Add(lastClock.TimeOfDay);
            }

            if (last < first || (!wholeDay && last == first))
            {
                error = wholeDay ? "结束日期不能早于开始日期。" : "结束时间必须晚于开始时间。";
                return false;
            }

            item = new CalendarEvent
            {
                Id = current == null ? Guid.NewGuid() : current.Id,
                Title = title.Text.Trim(),
                Start = first,
                End = last,
                AllDay = wholeDay,
                StartOnly = startOnly,
                Location = location.Text.Trim(),
                Notes = notes.Text.Trim(),
                ColorIndex = SelectedColor(),
                Category = CalendarPalette.Categories[SelectedColor()],
                ReminderMinutes = SelectedReminder()
            };
            if (current != null && current.ReminderDelivered && current.ReminderAt == item.ReminderAt)
                item.ReminderDelivered = true;
            error = "";
            return true;
        }

        private static string ClockText(DateTime date)
        {
            return date.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        private static DatePicker MakeDate(DateTime date, string automationId)
        {
            var picker = new DatePicker
            {
                SelectedDateFormat = DatePickerFormat.Short,
                SelectedDate = date,
                Text = date.ToString("d", CultureInfo.CurrentCulture),
                FirstDayOfWeek = DayOfWeek.Monday,
                MinHeight = 30
            };
            AutomationProperties.SetAutomationId(picker, automationId);
            picker.DateValidationError += delegate(object sender, DatePickerDateValidationErrorEventArgs args) { args.ThrowException = false; };
            return picker;
        }

        private static TextBox MakeTime(string time, string automationId, string label)
        {
            var box = new TextBox
            {
                Width = 64,
                Margin = new Thickness(6, 0, 0, 0),
                TextAlignment = TextAlignment.Center,
                Text = time,
                MaxLength = 5
            };
            AutomationProperties.SetAutomationId(box, automationId);
            AutomationProperties.SetName(box, label);
            return box;
        }

        private static void AddDateRow(StackPanel body, string label, DatePicker date, TextBox time)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(date);
            Grid.SetColumn(time, 1);
            row.Children.Add(time);
            Field(body, label, row, null);
            AutomationProperties.SetName(date, label + "日期");
        }

        private static T Field<T>(StackPanel body, string name, T input, string id) where T : FrameworkElement
        {
            var label = new TextBlock
            {
                Text = name,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, body.Children.Count == 0 ? 0 : 7, 0, 3)
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            body.Children.Add(label);
            body.Children.Add(input);
            AutomationProperties.SetLabeledBy(input, label);
            if (id != null)
                AutomationProperties.SetAutomationId(input, id);
            return input;
        }

        private void AddReminderOption(int minutes, int selected)
        {
            var option = new ComboBoxItem { Tag = minutes, Content = CalendarEvent.ReminderLabel(minutes) };
            reminder.Items.Add(option);
            if (minutes == selected)
                reminder.SelectedItem = option;
        }

        private void StartDateChanged(object sender, SelectionChangedEventArgs args)
        {
            if (!startDate.SelectedDate.HasValue)
                return;

            DateTime next = startDate.SelectedDate.Value;
            if (!endDate.SelectedDate.HasValue || endDate.SelectedDate == previousStartDate || endDate.SelectedDate < next)
                endDate.SelectedDate = next;
            previousStartDate = next;
        }

        private void UpdateTimeFields()
        {
            bool wholeDay = allDay.IsChecked == true;
            startTime.Visibility = wholeDay ? Visibility.Collapsed : Visibility.Visible;
            endTime.Visibility = startTime.Visibility;
            reminderHint.Visibility = SelectedReminder() < 0 ? Visibility.Collapsed : Visibility.Visible;
            reminderHint.Text = wholeDay ? "应用打开时提醒；全天事件按 09:00 计算。" : "应用打开时提醒。";
        }

        private int SelectedReminder()
        {
            var option = reminder.SelectedItem as ComboBoxItem;
            return option == null ? -1 : (int)option.Tag;
        }

        private void SuggestCategory(object sender, TextChangedEventArgs args)
        {
            if (!categoryChosen)
                colors[CalendarPalette.Infer(title.Text, location.Text)].IsChecked = true;
        }

        private int SelectedColor()
        {
            for (int index = 0; index < colors.Length; index++)
                if (colors[index].IsChecked == true)
                    return index;
            return CalendarPalette.Regular;
        }

        private string Draft()
        {
            return string.Join("\u001F", new[]
            {
                title.Text, allDay.IsChecked.ToString(), DraftDate(startDate), DraftDate(endDate), startTime.Text,
                endTime.Text, location.Text, notes.Text, SelectedReminder().ToString(), SelectedColor().ToString()
            });
        }

        private static string DraftDate(DatePicker picker)
        {
            DateTime parsed;
            return DateTime.TryParse(picker.Text, CultureInfo.CurrentCulture, DateTimeStyles.None, out parsed)
                ? parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : picker.Text;
        }
    }
}
