using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace MonthKeys
{
    internal sealed partial class CalendarWindow
    {
        private readonly CalendarStore store;
        private readonly Grid monthGrid;
        private readonly TextBlock monthLabel;
        private readonly Button previousKey;
        private readonly Button nextKey;
        private readonly Border drawer;
        private readonly TextBlock drawerTitle;
        private readonly ScrollViewer drawerScroll;
        private readonly StackPanel drawerBody;
        private readonly DockPanel actionButtons;
        private readonly TextBlock formError;
        private readonly Border reminderBanner;
        private readonly Button openReminder;
        private readonly DispatcherTimer clock;
        private readonly Dictionary<DateTime, Button> dayButtons = new Dictionary<DateTime, Button>();
        private readonly Queue<Guid> reminders = new Queue<Guid>();
        private readonly List<Action<DateTime>> monthColors = new List<Action<DateTime>>();
        private readonly List<Action<DateTime>> drawerColors = new List<Action<DateTime>>();

        private List<CalendarEvent> events;
        private DateTime viewMonth;
        private DateTime selectedDay;
        private DateTime paintedToday;
        private int visibleSlots;
        private EventEditor editor;
        private bool showingDay;
        private Action saveDraft;
        private CalendarEvent currentReminder;
        private Forms.NotifyIcon tray;
        private Drawing.Icon trayIcon;

        public CalendarWindow(Window window, CalendarStore store, List<CalendarEvent> events)
        {
            Window = window;
            this.store = store;
            this.events = events;
            selectedDay = DateTime.Today;
            viewMonth = MonthOf(selectedDay);

            monthGrid = Find<Grid>("MonthGrid");
            monthLabel = Find<TextBlock>("MonthLabel");
            previousKey = Find<Button>("PreviousKey");
            nextKey = Find<Button>("NextKey");
            drawer = Find<Border>("Drawer");
            drawerTitle = Find<TextBlock>("DrawerTitle");
            drawerScroll = Find<ScrollViewer>("DrawerScroll");
            drawerBody = Find<StackPanel>("DrawerBody");
            actionButtons = Find<DockPanel>("ActionButtons");
            formError = Find<TextBlock>("FormError");
            reminderBanner = Find<Border>("ReminderBanner");
            openReminder = Find<Button>("OpenReminder");

            previousKey.Click += delegate { MoveMonth(-1); };
            nextKey.Click += delegate { MoveMonth(1); };
            Find<Button>("TodayKey").Click += delegate { Navigate(DateTime.Today); };
            Find<Button>("NewKey").Click += delegate { if (CanLeaveEditor()) EditEvent(null, selectedDay); };
            Find<Button>("CloseDrawerKey").Click += delegate { CloseDrawer(); };
            Find<Button>("DismissReminder").Click += delegate { NextReminder(); };
            openReminder.Click += delegate { OpenReminderEvent(); };
            SetupNotes();
            EnableDateMoves();

            monthGrid.SizeChanged += delegate
            {
                if (MeasureEventSlots() != visibleSlots)
                    RenderMonth();
            };
            Window.SizeChanged += delegate { FitDrawer(); };
            Window.PreviewKeyDown += HandleShortcuts;
            Window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs args)
            {
                args.Cancel = !SaveNotes() || !CanLeaveEditor();
            };
            Window.Closed += delegate
            {
                clock.Stop();
                if (tray != null)
                    tray.Dispose();
                if (trayIcon != null)
                    trayIcon.Dispose();
            };

            clock = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(2)
            };
            clock.Tick += delegate { RefreshCalendar(); };
            Window.Activated += delegate { RefreshCalendar(); };
            Window.ContentRendered += delegate
            {
                CheckReminders();
                clock.Start();
            };
            RenderMonth();
        }

        public Window Window { get; private set; }

        private T Find<T>(string name) where T : FrameworkElement
        {
            return (T)Window.FindName(name);
        }

        private Brush Paint(string key)
        {
            return (Brush)Window.FindResource(key);
        }

        private static DateTime MonthOf(DateTime day)
        {
            return new DateTime(day.Year, day.Month, 1);
        }

        // Each day of a spanning event fades independently. All-day end dates are inclusive.
        private static DateTime SlotEnd(CalendarEvent item, DateTime day)
        {
            if (!item.AllDay && item.End.Date == day)
                return item.End;
            return day == DateTime.MaxValue.Date ? DateTime.MaxValue : day.AddDays(1);
        }

        // Recolor existing controls on a clock crossing, without replacing a focused row or draft.
        private static void TrackEnd(List<Action<DateTime>> scope, DateTime end, Action<bool> apply)
        {
            bool elapsed = DateTime.Now >= end;
            apply(elapsed);
            scope.Add(delegate(DateTime now)
            {
                bool past = now >= end;
                if (past == elapsed)
                    return;
                elapsed = past;
                apply(past);
            });
        }

        private void ColorEntry(List<Action<DateTime>> scope, CalendarEvent item, DateTime day, Button button, Border mark = null)
        {
            string color = CalendarPalette.Colors[item.DisplayColor];
            TrackEnd(scope, SlotEnd(item, day), delegate(bool past)
            {
                button.Style = (Style)Window.FindResource(past ? "PastEntry" : "FlatButton");
                button.Background = Paint(past ? "PastTint" : color + "Tint");
                if (mark != null)
                    mark.Background = Paint(past ? "PastMark" : color);
            });
        }

        private void RenderMonth()
        {
            RenderMonthAt(DateTime.Today);
        }

        private void RenderMonthAt(DateTime today)
        {
            paintedToday = today;
            monthLabel.Text = viewMonth.ToString("yyyy '年' M '月'", CultureInfo.CurrentCulture);
            previousKey.IsEnabled = viewMonth != DateTime.MinValue.Date;
            nextKey.IsEnabled = viewMonth != new DateTime(9999, 12, 1);

            int offset = ((int)viewMonth.DayOfWeek + 6) % 7;
            int days = DateTime.DaysInMonth(viewMonth.Year, viewMonth.Month);
            int rows = Math.Max(5, (offset + days + 6) / 7);
            monthGrid.Children.Clear();
            monthGrid.RowDefinitions.Clear();
            monthGrid.ColumnDefinitions.Clear();
            dayButtons.Clear();
            monthColors.Clear();
            for (int column = 0; column < 7; column++)
                monthGrid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int row = 0; row < rows; row++)
                monthGrid.RowDefinitions.Add(new RowDefinition());
            visibleSlots = MeasureEventSlots();

            long firstDayNumber = viewMonth.Ticks / TimeSpan.TicksPerDay;
            long lastSupported = DateTime.MaxValue.Ticks / TimeSpan.TicksPerDay;
            for (int index = 0; index < rows * 7; index++)
            {
                long dayNumber = firstDayNumber + index - offset;
                if (dayNumber < 0 || dayNumber > lastSupported)
                    continue;

                DateTime day = new DateTime(dayNumber * TimeSpan.TicksPerDay);
                var cell = MakeDay(day, index % 7, index / 7);
                Grid.SetColumn(cell, index % 7);
                Grid.SetRow(cell, index / 7);
                monthGrid.Children.Add(cell);
            }
        }

        private int MeasureEventSlots()
        {
            if (monthGrid.ActualHeight == 0 || monthGrid.RowDefinitions.Count == 0)
                return 2;
            double cellHeight = monthGrid.ActualHeight / monthGrid.RowDefinitions.Count;
            return Math.Max(1, Math.Min(4, (int)((cellHeight - 30) / 22)));
        }

        private Border MakeDay(DateTime day, int column, int row)
        {
            bool inMonth = day.Month == viewMonth.Month;
            string baseBrush = !inMonth ? "Adjacent" : (column >= 5 ? "Weekend" : "Surface");
            var cell = new Border
            {
                Background = Paint(baseBrush),
                Margin = new Thickness(column == 0 ? 0 : 1, row == 0 ? 0 : 1, 0, 0),
                ClipToBounds = true
            };
            var layers = new Grid();
            cell.Child = layers;

            List<CalendarEvent> items = EventsOn(day);
            string dateId = day.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            Button dayButton = MakeButton("", "Day_" + dateId, "DayButton", delegate { OpenDay(day); });
            AutomationProperties.SetName(dayButton, FullDate(day) + "，" + items.Count + " 项日程");
            dayButton.ToolTip = items.Count == 0 ? "在 " + ShortDate(day) + " 新建事件" : "查看 " + ShortDate(day) + " 的日程";
            layers.Children.Add(dayButton);
            dayButtons.Add(day, dayButton);

            var selection = new Border
            {
                BorderThickness = new Thickness(1),
                BorderBrush = day == selectedDay ? Paint("Blue") : Brushes.Transparent,
                IsHitTestVisible = false
            };
            dayButton.Tag = selection;
            layers.Children.Add(selection);

            var entries = new StackPanel { Margin = new Thickness(4, 3, 4, 1) };
            layers.Children.Add(entries);
            bool isToday = day == paintedToday;
            string dateInk = day < paintedToday ? (inMonth ? "PastDate" : "PastMark") : (inMonth ? "Ink" : "Faded");
            var number = new Border
            {
                Height = 24,
                MinWidth = 23,
                Margin = new Thickness(1, 0, 0, 1),
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(4),
                Background = isToday ? Paint("Red") : null,
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = day.Day.ToString(CultureInfo.CurrentCulture),
                    FontSize = 14,
                    FontWeight = inMonth ? FontWeights.SemiBold : FontWeights.Normal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = Paint(isToday ? "KeyInk" : dateInk)
                }
            };
            entries.Children.Add(number);

            int shown = items.Count <= visibleSlots ? items.Count : visibleSlots - 1;
            for (int index = 0; index < shown; index++)
                entries.Children.Add(MakeMonthEvent(items[index], day, dateId));
            if (shown < items.Count)
            {
                string caption = shown == 0 ? items.Count + " 项日程" : "还有 " + (items.Count - shown) + " 项";
                Button more = MakeButton(caption, "More_" + dateId, "FlatButton", delegate { OpenDay(day); });
                more.Background = Brushes.Transparent;
                more.BorderThickness = new Thickness(0);
                more.Padding = new Thickness(4, 0, 0, 0);
                more.HorizontalContentAlignment = HorizontalAlignment.Left;
                more.FontSize = 11;
                DateTime lastEnd = items.Skip(shown).Max(item => SlotEnd(item, day));
                TrackEnd(monthColors, lastEnd, delegate(bool past)
                {
                    more.Style = (Style)Window.FindResource(past ? "PastEntry" : "FlatButton");
                    if (past)
                        more.ClearValue(Control.ForegroundProperty);
                    else
                        more.Foreground = Paint("Muted");
                });
                more.Height = 20;
                entries.Children.Add(more);
            }
            return cell;
        }

        private Button MakeMonthEvent(CalendarEvent item, DateTime day, string dateId)
        {
            var strip = new Grid();
            strip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
            strip.ColumnDefinitions.Add(new ColumnDefinition());
            var mark = new Border
            {
                Margin = new Thickness(0, 3, 0, 3),
                CornerRadius = new CornerRadius(1)
            };
            strip.Children.Add(mark);
            var label = new TextBlock
            {
                Text = item.SlotLabel(day) + "  " + item.Title,
                Margin = new Thickness(4, 0, 3, 0),
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(label, 1);
            strip.Children.Add(label);

            Button button = MakeButton(strip, "Event_" + dateId + "_" + item.Id.ToString("N"), "FlatButton",
                delegate { if (CanLeaveEditor()) ShowDetails(item, day); });
            AutomationProperties.SetName(button, item.SlotLabel(day) + " " + item.Title);
            ColorEntry(monthColors, item, day, button, mark);
            button.BorderThickness = new Thickness(0);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Height = 20;
            button.Margin = new Thickness(0, 0, 0, 2);
            button.Padding = new Thickness(0);
            button.ToolTip = item.Title + Environment.NewLine + DateLine(item) + Environment.NewLine + "拖到其他日期可移动";
            EnableDrag(button, item, day);
            return button;
        }

        private List<CalendarEvent> EventsOn(DateTime day)
        {
            return events.Where(item => item.IsOn(day))
                .OrderByDescending(item => item.AllDay)
                .ThenBy(item => item.Start)
                .ThenBy(item => item.Title, StringComparer.CurrentCulture)
                .ToList();
        }

        private void SelectDay(DateTime day)
        {
            Button previous;
            if (dayButtons.TryGetValue(selectedDay, out previous))
                ((Border)previous.Tag).BorderBrush = Brushes.Transparent;
            selectedDay = day;
            Button button;
            if (dayButtons.TryGetValue(selectedDay, out button))
                ((Border)button.Tag).BorderBrush = Paint("Blue");
        }

        private void MoveMonth(int distance)
        {
            DateTime next = viewMonth.AddMonths(distance);
            Navigate(next.AddDays(Math.Min(selectedDay.Day, DateTime.DaysInMonth(next.Year, next.Month)) - 1));
        }

        private void Navigate(DateTime day)
        {
            if (!CanLeaveEditor())
                return;

            HideDrawer();
            selectedDay = day;
            viewMonth = MonthOf(day);
            RenderMonth();
        }

        private void OpenDay(DateTime day)
        {
            if (!CanLeaveEditor())
                return;
            FocusDateOnCalendar(day);
            if (EventsOn(day).Count == 0)
                EditEvent(null, day);
            else
                ShowDay(day);
        }

        private void FocusDateOnCalendar(DateTime day)
        {
            if (MonthOf(day) != viewMonth)
            {
                selectedDay = day;
                viewMonth = MonthOf(day);
                RenderMonth();
            }
            else
                SelectDay(day);
        }

        private void ShowDay(DateTime day)
        {
            SelectDay(day);
            BeginDrawer(day.ToString("M'月'd'日'  ·  dddd", CultureInfo.CurrentCulture));
            showingDay = true;
            foreach (CalendarEvent item in EventsOn(day))
            {
                var label = new TextBlock { Text = item.SlotLabel(day) + "  " + item.Title, FontSize = 14, TextWrapping = TextWrapping.Wrap };
                var button = MakeButton(label, "DayEvent_" + item.Id.ToString("N"), "FlatButton",
                    delegate { ShowDetails(item, day); });
                AutomationProperties.SetName(button, item.SlotLabel(day) + " " + item.Title);
                ColorEntry(drawerColors, item, day, button);
                EnableDrag(button, item, day);
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.Margin = new Thickness(0, 0, 0, 7);
                button.Padding = new Thickness(9, 7, 9, 7);
                drawerBody.Children.Add(button);
            }
            AddAction("＋ 新建", "NewOnDay", Dock.Right, "Blue", delegate { EditEvent(null, day); });
        }

        private void ShowDetails(CalendarEvent item, DateTime day)
        {
            SelectDay(day);
            BeginDrawer("事件详情");
            var title = Paragraph(item.Title, "Ink", 25);
            title.FontWeight = FontWeights.SemiBold;
            AutomationProperties.SetAutomationId(title, "DetailTitle");
            drawerBody.Children.Add(title);

            string color = CalendarPalette.Colors[item.DisplayColor];
            var time = Paragraph(DateLine(item), "Ink", 13);
            time.LineHeight = 21;
            AutomationProperties.SetAutomationId(time, "DetailTime");
            var timeBox = new Border
            {
                Child = time,
                BorderThickness = new Thickness(3, 0, 0, 0),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(9, 8, 9, 8),
                Margin = new Thickness(0, 12, 0, 4)
            };
            TrackEnd(drawerColors, SlotEnd(item, day), delegate(bool past)
            {
                timeBox.Background = Paint(past ? "PastTint" : color + "Tint");
                timeBox.BorderBrush = Paint(past ? "PastMark" : color);
                time.Foreground = Paint(past ? "Faded" : "Ink");
            });
            drawerBody.Children.Add(timeBox);

            AddDetail("地点", item.Location, "DetailLocation");
            if (item.ReminderMinutes >= 0)
            {
                string reminder = CalendarEvent.ReminderLabel(item.ReminderMinutes);
                AddDetail("提醒", item.AllDay ? reminder + "（按全天事件当天 09:00 计算）" : reminder, "DetailReminder");
            }
            AddDetail("备注", item.Notes, "DetailNotes");
            Button edit = AddAction("编辑", "EditEvent", Dock.Right, "Green", delegate { EditEvent(item, day); });
            Button delete = AddAction("删除", "DeleteEvent", Dock.Left, null, delegate { ConfirmRemoval(item, day); });
            delete.Foreground = Paint("Red");
            Window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate { if (edit.IsVisible) edit.Focus(); }));
        }

        private void AddDetail(string label, string value, string automationId)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;
            TextBlock heading = Paragraph(label, "Muted", 12);
            heading.Margin = new Thickness(0, 13, 0, 3);
            heading.FontWeight = FontWeights.SemiBold;
            drawerBody.Children.Add(heading);
            TextBlock detail = Paragraph(value, "Ink", 13);
            detail.LineHeight = 20;
            AutomationProperties.SetAutomationId(detail, automationId);
            drawerBody.Children.Add(detail);
        }

        private void EditEvent(CalendarEvent item, DateTime day)
        {
            SelectDay(day);
            BeginDrawer(item == null ? "新建事件" : "编辑事件");
            var draft = new EventEditor(drawerBody, item, day);
            editor = draft;
            saveDraft = delegate { SaveEvent(draft, item, day); };
            Button save = AddAction("保存", "SaveEvent", Dock.Right, "Green", delegate { saveDraft(); });
            save.IsDefault = true;
            AddAction("取消", "CancelEdit", Dock.Left, null, CloseDrawer);
            Window.Dispatcher.BeginInvoke(DispatcherPriority.Input,
                new Action(delegate { if (editor == draft) draft.FocusTitle(); }));
        }

        private void SaveEvent(EventEditor draft, CalendarEvent current, DateTime day)
        {
            CalendarEvent item;
            string error;
            if (!draft.TryRead(current, out item, out error))
            {
                ShowError(error);
                return;
            }

            if (WriteChanges(delegate(List<CalendarEvent> updated)
            {
                if (current == null)
                    updated.Add(item);
                else
                {
                    int index = updated.FindIndex(entry => entry.Id == current.Id);
                    if (index < 0)
                        throw new InvalidOperationException("原事件已不存在，未覆盖其他日程。");
                    if (updated[index].ReminderAt == item.ReminderAt)
                        item.ReminderDelivered = updated[index].ReminderDelivered;
                    updated[index] = item;
                }
                return true;
            }))
            {
                ClearUndo(item.Id);
                selectedDay = item.IsOn(day) ? day : item.Start.Date;
                viewMonth = MonthOf(selectedDay);
                RenderMonth();
                ShowDetails(item, selectedDay);
            }
        }

        private void ConfirmRemoval(CalendarEvent item, DateTime day)
        {
            actionButtons.Children.Clear();
            ShowError("删除这条日程？");
            AddAction("确认删除", "ConfirmDelete", Dock.Right, "Red", delegate { RemoveEvent(item); });
            Button cancel = AddAction("取消", "CancelDelete", Dock.Left, null, delegate { ShowDetails(item, day); });
            cancel.Focus();
        }

        private void RemoveEvent(CalendarEvent item)
        {
            if (WriteChanges(updated => updated.RemoveAll(entry => entry.Id == item.Id) > 0))
            {
                ClearUndo(item.Id);
                if (currentReminder != null && currentReminder.Id == item.Id)
                    NextReminder();
                RenderMonth();
                if (EventsOn(selectedDay).Count > 0)
                    ShowDay(selectedDay);
                else
                    CloseDrawer();
            }
        }

        private bool WriteChanges(Func<List<CalendarEvent>, bool> change)
        {
            try
            {
                events = store.Change(change);
                return true;
            }
            catch (IOException error) { ShowError("无法保存：" + error.Message); }
            catch (UnauthorizedAccessException error) { ShowError("无法保存：" + error.Message); }
            catch (InvalidOperationException error) { ShowError("无法保存：" + error.Message); }
            return false;
        }

        private void BeginDrawer(string title)
        {
            drawerColors.Clear();
            showingDay = false;
            editor = null;
            saveDraft = null;
            drawerBody.Children.Clear();
            actionButtons.Children.Clear();
            formError.Visibility = Visibility.Collapsed;
            drawerTitle.Text = title;
            drawer.Visibility = Visibility.Visible;
            FitDrawer();
            drawerScroll.ScrollToTop();
        }

        private void HideDrawer()
        {
            drawerColors.Clear();
            showingDay = false;
            editor = null;
            saveDraft = null;
            drawer.Visibility = Visibility.Collapsed;
            drawerBody.Children.Clear();
            actionButtons.Children.Clear();
        }

        private void CloseDrawer()
        {
            if (!CanLeaveEditor())
                return;

            HideDrawer();
            Button dayButton;
            if (dayButtons.TryGetValue(selectedDay, out dayButton))
                dayButton.Focus();
        }

        private void FitDrawer()
        {
            if (drawer.Visibility == Visibility.Visible && Window.ActualWidth > 0)
                drawer.Width = Math.Max(245, Math.Min(312, Window.ActualWidth * 0.32));
        }

        private bool CanLeaveEditor()
        {
            if (editor == null || !editor.HasChanges)
                return true;

            var dialog = new Window
            {
                Title = "未保存的事件",
                Owner = Window,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.Height,
                Width = 340,
                Background = Paint("Panel"),
                Foreground = Paint("Ink"),
                FontFamily = Window.FontFamily,
                FontSize = Window.FontSize
            };
            Program.UseDarkCaption(dialog);
            var content = new StackPanel { Margin = new Thickness(16) };
            var buttons = new DockPanel { Margin = new Thickness(0, 15, 0, 0), LastChildFill = false };
            Button keep = MakeButton("继续编辑", "KeepEditing", "FlatButton", delegate { dialog.DialogResult = false; });
            keep.IsCancel = true;
            keep.IsDefault = true;
            DockPanel.SetDock(keep, Dock.Right);
            buttons.Children.Add(keep);
            Button discard = MakeButton("放弃修改", "DiscardDraft", "FlatButton", delegate { dialog.DialogResult = true; });
            discard.Foreground = Paint("Red");
            buttons.Children.Add(discard);
            content.Children.Add(Paragraph("还没有保存。放弃这次修改？", "Ink", 14));
            content.Children.Add(buttons);
            dialog.Content = content;
            dialog.Loaded += delegate { keep.Focus(); };
            return dialog.ShowDialog() == true;
        }

        private void ShowError(string message)
        {
            formError.Text = message;
            formError.Visibility = Visibility.Visible;
        }

        private void HandleShortcuts(object sender, KeyEventArgs args)
        {
            if (NotesVisible)
            {
                HandleNoteKeys(args);
                return;
            }
            if (args.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (CanLeaveEditor())
                    EditEvent(null, selectedDay);
                args.Handled = true;
            }
            else if (saveDraft != null && args.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            {
                saveDraft();
                args.Handled = true;
            }
            else if (args.Key == Key.Escape && drawer.Visibility == Visibility.Visible && (editor == null || !editor.CalendarIsOpen))
            {
                CloseDrawer();
                args.Handled = true;
            }
        }

        private Button AddAction(string caption, string id, Dock dock, string color, Action action)
        {
            Button button = MakeButton(caption, id, "FlatButton", action);
            if (color != null)
            {
                button.Background = Paint(color);
                button.Foreground = Paint("KeyInk");
            }
            button.MinWidth = 62;
            button.MinHeight = 32;
            DockPanel.SetDock(button, dock);
            actionButtons.Children.Add(button);
            return button;
        }

        private Button MakeButton(object content, string id, string style, Action action)
        {
            var result = new Button { Content = content, Style = (Style)Window.FindResource(style) };
            AutomationProperties.SetAutomationId(result, id);
            result.Click += delegate { action(); };
            return result;
        }

        private TextBlock Paragraph(string value, string brush, double size)
        {
            return new TextBlock
            {
                Text = value,
                Foreground = Paint(brush),
                FontSize = size,
                TextWrapping = TextWrapping.Wrap
            };
        }

        private static string ShortDate(DateTime day)
        {
            return day.ToString("M'月'd'日'", CultureInfo.CurrentCulture);
        }

        private static string FullDate(DateTime day)
        {
            return day.ToString("yyyy'年'M'月'd'日'", CultureInfo.CurrentCulture);
        }

        private static string DateLine(CalendarEvent item)
        {
            string start = FullDate(item.Start);
            string end = FullDate(item.End);
            if (item.AllDay)
                return item.Start.Date == item.End.Date ? start + " · 全天" : start + " 至 " + end + "\n全天";

            string firstTime = item.Start.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (item.StartOnly)
                return start + "\n" + firstTime;
            string lastTime = item.End.ToString("HH:mm", CultureInfo.InvariantCulture);
            return item.Start.Date == item.End.Date
                ? start + "\n" + firstTime + "–" + lastTime
                : start + " " + firstTime + " 至\n" + end + " " + lastTime;
        }

        private void RefreshCalendar()
        {
            // Rebuild only the calendar and any open day list. Never discard an unsaved form.
            try
            {
                if (store.HasChanges)
                {
                    events = store.Read();
                    RenderMonth();
                    if (showingDay)
                        ShowDay(selectedDay);
                }
            }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }
            catch (InvalidOperationException) { return; }
            CheckReminders();
        }

        private void RefreshColors(DateTime now)
        {
            if (now.Date != paintedToday)
                RenderMonthAt(now.Date);
            foreach (var update in monthColors)
                update(now);
            foreach (var update in drawerColors)
                update(now);
        }

        private void CheckReminders()
        {
            DateTime now = DateTime.Now;
            RefreshColors(now);
            var due = events.Where(item => !item.ReminderDelivered && item.ReminderAt.HasValue &&
                item.ReminderAt.Value <= now && now - item.ReminderAnchor <= TimeSpan.FromMinutes(15) &&
                !reminders.Contains(item.Id))
                .OrderBy(item => item.ReminderAnchor)
                .ToList();
            if (due.Count == 0)
                return;

            foreach (CalendarEvent item in due)
                reminders.Enqueue(item.Id);

            if (currentReminder == null)
                NextReminder();
        }

        private void NextReminder()
        {
            currentReminder = null;
            while (reminders.Count != 0 && currentReminder == null)
            {
                Guid id = reminders.Dequeue();
                var item = events.Find(entry => entry.Id == id);
                if (item != null && !item.ReminderDelivered && item.ReminderAt.HasValue &&
                    item.ReminderAt.Value <= DateTime.Now)
                    currentReminder = item;
            }

            if (currentReminder == null)
            {
                reminderBanner.Visibility = Visibility.Collapsed;
                if (tray != null)
                    tray.Visible = false;
                return;
            }

            var notice = Paragraph("日程提醒 · " + currentReminder.Title, "Ink", 13);
            openReminder.Content = notice;
            AutomationProperties.SetName(openReminder, notice.Text);
            reminderBanner.Visibility = Visibility.Visible;
            currentReminder.ReminderDelivered = true;
            // Mark only the reminder being shown, so queued events can still alert after a restart.
            try
            {
                bool changed = store.HasChanges;
                int previousCount = events.Count;
                events = store.Change(delegate(List<CalendarEvent> latest)
                {
                    var entry = latest.Find(candidate => candidate.Id == currentReminder.Id);
                    if (entry == null || entry.ReminderDelivered || entry.ReminderAt != currentReminder.ReminderAt)
                        return false;
                    entry.ReminderDelivered = true;
                    return true;
                });
                if (changed || events.Count != previousCount)
                {
                    RenderMonth();
                    if (showingDay)
                        ShowDay(selectedDay);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (InvalidOperationException) { }
            if (!Window.IsActive)
                NotifyWhileUnfocused(currentReminder.Title);
        }

        private void NotifyWhileUnfocused(string title)
        {
            if (tray == null)
            {
                trayIcon = Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
                tray = new Forms.NotifyIcon
                {
                    Icon = trayIcon ?? Drawing.SystemIcons.Information,
                    Text = "日历"
                };
                tray.BalloonTipClicked += delegate { Window.Dispatcher.BeginInvoke(new Action(OpenReminderEvent)); };
                tray.Click += delegate { Window.Dispatcher.BeginInvoke(new Action(OpenReminderEvent)); };
            }

            tray.Visible = true;
            tray.ShowBalloonTip(5500, "日历", title, Forms.ToolTipIcon.None);
        }

        private void OpenReminderEvent()
        {
            if (currentReminder == null || !SaveNotes() || !CanLeaveEditor())
                return;
            if (NotesVisible)
                SwitchToMonth();
            CalendarEvent item = events.Find(entry => entry.Id == currentReminder.Id);
            if (item != null)
            {
                if (Window.WindowState == WindowState.Minimized)
                    Window.WindowState = WindowState.Normal;
                Window.Activate();
                FocusDateOnCalendar(item.Start.Date);
                ShowDetails(item, item.Start.Date);
            }
            NextReminder();
        }
    }
}
