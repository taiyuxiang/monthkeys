using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace MonthKeys
{
    internal sealed partial class CalendarWindow
    {
        private static readonly string[] NoteColors = { "NoteRed", "NoteBlue", "NoteYellow", "NoteGreen" };
        private Grid cards;
        private ScrollViewer notesPage;
        private TextBlock noteStatus;
        private Button undoNote;
        private bool notesLoaded;
        private bool notesDirty;
        private bool singleColumn;
        private readonly Stack<KeyValuePair<int, Memo>> removedNotes = new Stack<KeyValuePair<int, Memo>>();
        private readonly DispatcherTimer noteSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        private readonly DispatcherTimer scrollWhileDragging = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
        private Thumb activeGrip;
        private Border dropCard;

        private bool NotesVisible { get { return notesPage.Visibility == Visibility.Visible; } }

        private void SetupNotes()
        {
            cards = Find<Grid>("Cards");
            notesPage = Find<ScrollViewer>("NotesPage");
            noteStatus = Find<TextBlock>("NoteStatus");
            undoNote = Find<Button>("UndoNote");
            Find<Button>("ShowNotes").Click += delegate { OpenNotes(); };
            Find<Button>("BackToMonth").Click += delegate { SwitchToMonth(); };
            Find<Button>("NewNote").Click += delegate { NewNote(); };
            undoNote.Click += delegate { RestoreNote(); };
            noteSaveTimer.Tick += delegate { SaveNotes(); };
            scrollWhileDragging.Tick += delegate
            {
                double y = Mouse.GetPosition(notesPage).Y;
                if (y < 32)
                    notesPage.ScrollToVerticalOffset(notesPage.VerticalOffset - 18);
                else if (y > notesPage.ActualHeight - 32)
                    notesPage.ScrollToVerticalOffset(notesPage.VerticalOffset + 18);
                HighlightDropTarget(Mouse.GetPosition(notesPage));
            };
            cards.SizeChanged += delegate
            {
                bool narrow = cards.ActualWidth < 620;
                if (singleColumn == narrow)
                    return;
                singleColumn = narrow;
                ArrangeNotes();
            };
        }

        private void OpenNotes()
        {
            if (!notesLoaded)
            {
                List<Memo> notes;
                try { notes = store.ReadNotes(); }
                catch (Exception error)
                {
                    MessageBox.Show(Window, "无法读取备忘录，原文件未改动。\n" + error.Message,
                        "备忘录", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
                foreach (Memo note in notes)
                    cards.Children.Add(CreateCard(note));
                notesLoaded = true;
                ArrangeNotes();
            }

            // Keep the original month, selection and any unfinished event editor alive.
            Find<Grid>("CalendarPage").Visibility = Visibility.Collapsed;
            Find<Grid>("CalendarHeader").Visibility = Visibility.Collapsed;
            Find<DockPanel>("NotesHeader").Visibility = Visibility.Visible;
            notesPage.Visibility = Visibility.Visible;
            if (cards.Children.Count == 0)
                NewNote();
            else
                Find<Button>("BackToMonth").Focus();
        }

        private void SwitchToMonth()
        {
            if (!SaveNotes())
                return;
            notesPage.Visibility = Visibility.Collapsed;
            Find<DockPanel>("NotesHeader").Visibility = Visibility.Collapsed;
            Find<Grid>("CalendarHeader").Visibility = Visibility.Visible;
            Find<Grid>("CalendarPage").Visibility = Visibility.Visible;
            Find<Button>("ShowNotes").Focus();
        }

        private void HandleNoteKeys(KeyEventArgs args)
        {
            if (activeGrip != null)
            {
                if (args.Key == Key.Escape)
                    activeGrip.CancelDrag();
                args.Handled = true;
                return;
            }
            if (args.Key == Key.Escape)
                SwitchToMonth();
            else if (Keyboard.Modifiers == ModifierKeys.Control && args.Key == Key.N)
                NewNote();
            else if (Keyboard.Modifiers == ModifierKeys.Control && args.Key == Key.S)
                SaveNotes();
            else
                return;
            args.Handled = true;
        }

        private void NewNote()
        {
            var card = cards.Children.Cast<Border>().FirstOrDefault(entry => !HasText((Memo)entry.Tag));
            if (card == null)
                card = CreateCard(new Memo { Id = Guid.NewGuid(), Title = "", Body = "" });
            else
                cards.Children.Remove(card);
            cards.Children.Insert(0, card);
            ArrangeNotes();
            notesPage.ScrollToTop();
            Window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate
            {
                if (NotesVisible && card.IsVisible)
                    card.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }));
        }

        private Border CreateCard(Memo note)
        {
            string id = note.Id.ToString("N");
            var content = new DockPanel();
            var card = new Border
            {
                Tag = note, Child = content, Margin = new Thickness(6), Padding = new Thickness(14, 10, 14, 14),
                CornerRadius = new CornerRadius(9),
                BorderBrush = Paint("NoteRule"), BorderThickness = new Thickness(1)
            };
            AutomationProperties.SetAutomationId(card, "Card_" + id);

            var bar = new DockPanel { Margin = new Thickness(-7, 0, -3, 8) };
            DockPanel.SetDock(bar, Dock.Top);
            content.Children.Add(bar);
            var grip = new Thumb { Style = (Style)Window.FindResource("NoteGrip"), ToolTip = "拖动调整顺序" };
            AutomationProperties.SetName(grip, "移动便签");
            AutomationProperties.SetAutomationId(grip, "Grip_" + id);
            EnableNoteDrag(grip, card);
            bar.Children.Add(grip);

            var remove = MakeButton("×", "RemoveNote_" + id, "NoteAction", delegate { DeleteNote(card); });
            remove.FontSize = 18;
            remove.ToolTip = "删除便签";
            AutomationProperties.SetName(remove, "删除便签");
            DockPanel.SetDock(remove, Dock.Right);
            bar.Children.Add(remove);
            var width = new Button
            {
                Style = (Style)Window.FindResource("NoteAction"), Content = note.Wide ? "半宽" : "通栏"
            };
            AutomationProperties.SetAutomationId(width, "Width_" + id);
            width.Click += delegate
            {
                note.Wide = !note.Wide;
                width.Content = note.Wide ? "半宽" : "通栏";
                ArrangeNotes();
                MarkNotesChanged();
            };
            DockPanel.SetDock(width, Dock.Right);
            bar.Children.Add(width);

            var title = NoteField("标题（可选）", "NoteTitle_" + id, note.Title);
            title.FontWeight = FontWeights.SemiBold;
            title.FontSize = 18;
            title.TextChanged += delegate { note.Title = title.Text; MarkNotesChanged(); };
            bar.Children.Add(title);
            KeyboardNavigation.SetTabIndex(title, 0);

            var line = new Border { Height = 1, Background = Paint("NoteRule"), Margin = new Thickness(0, 0, 0, 10) };
            DockPanel.SetDock(line, Dock.Top);
            content.Children.Add(line);
            var body = NoteField("写点什么…", "NoteBody_" + id, note.Body);
            body.TextWrapping = TextWrapping.Wrap;
            body.AcceptsReturn = true;
            body.VerticalContentAlignment = VerticalAlignment.Top;
            body.MinHeight = 126;
            body.MaxHeight = 420;
            body.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            TextBlock.SetLineHeight(body, 24);
            body.TextChanged += delegate { note.Body = body.Text; MarkNotesChanged(); };
            title.PreviewKeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.Key == Key.Enter)
                {
                    body.Focus();
                    args.Handled = true;
                }
            };
            content.Children.Add(body);
            return card;
        }

        private TextBox NoteField(string hint, string id, string value)
        {
            var field = new TextBox { Tag = hint, Style = (Style)Window.FindResource("NoteText"), Text = value ?? "" };
            AutomationProperties.SetAutomationId(field, id);
            AutomationProperties.SetName(field, hint);
            return field;
        }

        private void ArrangeNotes()
        {
            cards.RowDefinitions.Clear();
            int column = 0;
            for (int index = 0; index < cards.Children.Count; index++)
            {
                var card = (Border)cards.Children[index];
                card.Background = Paint(NoteColors[index % NoteColors.Length]);
                bool wide = singleColumn || ((Memo)card.Tag).Wide;
                if (column == 0 || wide)
                {
                    cards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    column = 0;
                }
                Grid.SetRow(card, cards.RowDefinitions.Count - 1);
                Grid.SetColumn(card, column);
                Grid.SetColumnSpan(card, wide ? 2 : 1);
                column = wide ? 0 : 1 - column;
            }
        }

        private void DeleteNote(Border card)
        {
            var note = (Memo)card.Tag;
            if (HasText(note))
            {
                removedNotes.Push(new KeyValuePair<int, Memo>(cards.Children.IndexOf(card), note));
                undoNote.Visibility = Visibility.Visible;
            }
            cards.Children.Remove(card);
            ArrangeNotes();
            if (HasText(note))
                MarkNotesChanged();
        }

        private void RestoreNote()
        {
            var removed = removedNotes.Pop();
            var card = CreateCard(removed.Value);
            cards.Children.Insert(Math.Min(removed.Key, cards.Children.Count), card);
            undoNote.Visibility = removedNotes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ArrangeNotes();
            card.BringIntoView();
            MarkNotesChanged();
        }

        private void EnableNoteDrag(Thumb grip, Border card)
        {
            grip.DragStarted += delegate
            {
                activeGrip = grip;
                card.Opacity = 0.55;
                scrollWhileDragging.Start();
            };
            grip.DragDelta += delegate { HighlightDropTarget(Mouse.GetPosition(notesPage)); };
            grip.DragCompleted += delegate(object sender, DragCompletedEventArgs args)
            {
                scrollWhileDragging.Stop();
                card.Opacity = 1;
                activeGrip = null;
                Border target = dropCard;
                SetDropCard(null);
                if (args.Canceled || target == null || target == card)
                    return;
                int index = cards.Children.IndexOf(target);
                cards.Children.Remove(card);
                cards.Children.Insert(index, card);
                ArrangeNotes();
                MarkNotesChanged();
            };
        }

        private void HighlightDropTarget(Point position)
        {
            if (!new Rect(notesPage.RenderSize).Contains(position))
            {
                SetDropCard(null);
                return;
            }
            foreach (Border card in cards.Children)
            {
                if (new Rect(card.RenderSize).Contains(notesPage.TranslatePoint(position, card)))
                {
                    SetDropCard(card);
                    return;
                }
            }
            SetDropCard(null);
        }

        private void SetDropCard(Border target)
        {
            if (dropCard == target)
                return;
            if (dropCard != null)
                dropCard.BorderBrush = Paint("NoteRule");
            dropCard = target;
            if (dropCard != null)
                dropCard.BorderBrush = Paint("NoteDrop");
        }

        private static bool HasText(Memo note)
        {
            return !string.IsNullOrEmpty(note.Title) || !string.IsNullOrEmpty(note.Body);
        }

        private void MarkNotesChanged()
        {
            notesDirty = true;
            noteStatus.Text = "保存中…";
            noteSaveTimer.Stop();
            noteSaveTimer.Start();
        }

        private bool SaveNotes()
        {
            noteSaveTimer.Stop();
            if (!notesDirty)
                return true;
            try
            {
                store.SaveNotes(cards.Children.Cast<Border>().Select(card => (Memo)card.Tag).Where(HasText).ToList());
                notesDirty = false;
                noteStatus.Foreground = Paint("Muted");
                noteStatus.Text = "已保存";
                noteStatus.ToolTip = null;
                return true;
            }
            catch (Exception error)
            {
                noteStatus.Foreground = Paint("Red");
                noteStatus.Text = "未保存，按 Ctrl+S 重试";
                noteStatus.ToolTip = error.Message;
                return false;
            }
        }
    }
}
