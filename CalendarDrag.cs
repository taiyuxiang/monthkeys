using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace MonthKeys
{
    internal sealed partial class CalendarWindow
    {
        private Button undoMove;
        private TextBlock moveHint;
        private CalendarEvent dragging;
        private DateTime sourceDay;
        private DateTime initialMonth;
        private DateTime? hoveredDay;
        private readonly DispatcherTimer turnPage = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
        private int pageDirection;
        private CalendarEvent beforeMove;
        private DateTime previousDay;
        private DateTime movedStart;

        private void EnableDateMoves()
        {
            moveHint = Find<TextBlock>("MoveHint");
            undoMove = Find<Button>("UndoMove");
            undoMove.Click += delegate { UndoMove(); };
            monthGrid.PreviewMouseMove += delegate(object sender, MouseEventArgs args)
            {
                if (dragging != null)
                    TrackTarget(args.GetPosition(Window));
            };
            monthGrid.PreviewMouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs args)
            {
                if (dragging == null)
                    return;
                args.Handled = true;
                FinishDrag(args.GetPosition(Window));
            };
            monthGrid.LostMouseCapture += delegate
            {
                if (dragging != null && !monthGrid.IsMouseCaptured)
                    EndDrag();
            };
            Window.Deactivated += delegate { if (dragging != null) EndDrag(); };
            Window.PreviewKeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (NotesVisible)
                    return;
                if (dragging != null)
                {
                    if (args.Key == Key.Escape)
                        EndDrag();
                    args.Handled = true;
                }
                else if (args.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && editor == null && beforeMove != null)
                {
                    UndoMove();
                    args.Handled = true;
                }
            };
            turnPage.Tick += delegate
            {
                turnPage.Stop();
                if (dragging == null || pageDirection == 0)
                    return;
                viewMonth = viewMonth.AddMonths(pageDirection);
                RenderMonth();
                moveHint.Text = "拖到目标日期，松开移动";
            };
        }

        private void EnableDrag(Button button, CalendarEvent item, DateTime day)
        {
            Point origin = new Point();
            button.PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs args)
            {
                origin = args.GetPosition(Window);
            };
            button.PreviewMouseMove += delegate(object sender, MouseEventArgs args)
            {
                if (!button.IsMouseCaptured || args.LeftButton != MouseButtonState.Pressed || dragging != null)
                    return;
                Point position = args.GetPosition(Window);
                Vector offset = position - origin;
                if (Math.Abs(offset.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(offset.Y) < SystemParameters.MinimumVerticalDragDistance)
                    return;

                args.Handled = BeginDrag(item, day, position);
            };
        }

        private bool BeginDrag(CalendarEvent item, DateTime day, Point position)
        {
            // Moving capture off the button cancels its normal click, even on a cancelled drop.
            if (!monthGrid.CaptureMouse())
                return false;
            dragging = item;
            sourceDay = day;
            initialMonth = viewMonth;
            Mouse.OverrideCursor = Cursors.SizeAll;
            TrackTarget(position);
            return true;
        }

        private bool ContainsPoint(FrameworkElement element, Point windowPosition)
        {
            Point local = Window.TranslatePoint(windowPosition, element);
            return new Rect(element.RenderSize).Contains(local);
        }

        private DateTime? DayAt(Point position)
        {
            if (!ContainsPoint(monthGrid, position))
                return null;
            foreach (var pair in dayButtons)
                if (ContainsPoint(pair.Value, position))
                    return pair.Key;
            return null;
        }

        private void TrackTarget(Point position)
        {
            DateTime? target = DayAt(position);
            int direction = 0;
            if (previousKey.IsEnabled && ContainsPoint(previousKey, position))
                direction = -1;
            if (nextKey.IsEnabled && ContainsPoint(nextKey, position))
                direction = 1;
            if (direction != pageDirection)
            {
                turnPage.Stop();
                pageDirection = direction;
                if (direction != 0)
                    turnPage.Start();
            }
            if (target != hoveredDay)
            {
                ResetHighlight();
                hoveredDay = target;
                if (target.HasValue)
                {
                    Border highlight = (Border)dayButtons[target.Value].Tag;
                    highlight.BorderThickness = new Thickness(2);
                    highlight.BorderBrush = Paint("Blue");
                    highlight.Background = new SolidColorBrush(Color.FromArgb(32, 153, 189, 224));
                }
            }
            moveHint.Text = target.HasValue ? "移到 " + ShortDate(target.Value) + "  ·  " + dragging.Title
                : "停在翻月键上可跨月，Esc 取消";
        }

        private void ResetHighlight()
        {
            Button button;
            if (hoveredDay.HasValue && dayButtons.TryGetValue(hoveredDay.Value, out button))
            {
                Border highlight = (Border)button.Tag;
                highlight.BorderThickness = new Thickness(1);
                highlight.BorderBrush = selectedDay == hoveredDay ? Paint("Blue") : Brushes.Transparent;
                highlight.Background = null;
            }
            hoveredDay = null;
        }

        private void EndDrag()
        {
            dragging = null;
            ResetHighlight();
            turnPage.Stop();
            pageDirection = 0;
            moveHint.Text = "";
            Mouse.OverrideCursor = null;
            if (monthGrid.IsMouseCaptured)
                monthGrid.ReleaseMouseCapture();
            if (viewMonth != initialMonth)
            {
                viewMonth = initialMonth;
                RenderMonth();
            }
        }

        private void FinishDrag(Point position)
        {
            DateTime? target = DayAt(position);
            CalendarEvent item = dragging;
            EndDrag();
            if (!target.HasValue || target == sourceDay || !CanLeaveEditor())
                return;
            int days = (target.Value - sourceDay).Days;
            try
            {
                Move(item, item.Start, item.Start.AddDays(days), item.End.AddDays(days), target.Value, false);
            }
            catch (ArgumentOutOfRangeException) { moveHint.Text = "移动后日期超出范围"; }
        }

        private void Move(CalendarEvent original, DateTime expected, DateTime start, DateTime end, DateTime focus, bool undo)
        {
            CalendarEvent changed = null;
            if (!WriteChanges(delegate(List<CalendarEvent> latest)
            {
                changed = latest.Find(entry => entry.Id == original.Id);
                if (changed == null || changed.Start != expected)
                    throw new InvalidOperationException("这条日程已有变化，请重新选择。");
                changed.Start = start;
                changed.End = changed.StartOnly ? CalendarEvent.PointEnd(start) : end;
                changed.ReminderDelivered = undo && original.ReminderDelivered;
                return true;
            }))
            {
                moveHint.Text = formError.Text;
                return;
            }

            beforeMove = undo ? null : original;
            previousDay = sourceDay;
            movedStart = start;
            undoMove.Visibility = undo ? Visibility.Collapsed : Visibility.Visible;
            selectedDay = focus;
            viewMonth = MonthOf(focus);
            RenderMonth();
            if (drawer.IsVisible)
                ShowDetails(changed, focus);
            moveHint.Text = (undo ? "已撤销移动" : "已移到 " + ShortDate(focus)) + "  ·  " + changed.Title;
        }

        private void UndoMove()
        {
            if (beforeMove != null && CanLeaveEditor())
                Move(beforeMove, movedStart, beforeMove.Start, beforeMove.End, previousDay, true);
        }

        private void ClearUndo(Guid id)
        {
            if (beforeMove == null || beforeMove.Id != id)
                return;
            beforeMove = null;
            undoMove.Visibility = Visibility.Collapsed;
            moveHint.Text = "";
        }
    }
}
