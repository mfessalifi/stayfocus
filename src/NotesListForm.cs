using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace StayFocus
{
    /// <summary>A list box that reports a press-and-move to its owner instead of changing the selection as the mouse moves.</summary>
    class RowList : ListBox
    {
        const int WM_MOUSEMOVE = 0x0200;
        const int MK_LBUTTON = 0x0001;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_MOUSEMOVE && (m.WParam.ToInt64() & MK_LBUTTON) != 0)
            {
                int packed = unchecked((int)m.LParam.ToInt64());
                OnMouseMove(new MouseEventArgs(MouseButtons.Left, 0, unchecked((short)packed), unchecked((short)(packed >> 16)), 0));
                return;
            }
            base.WndProc(ref m);
        }
    }

    /// <summary>
    /// The notes list: one small window on the desktop with a line per note, grouped by status (Doing first)
    /// and, inside a group, in the order the user chose. Click a line to open its note, drag a line to change
    /// the order, right-click for more. It appears and disappears with the notes.
    /// </summary>
    class NotesListForm : Form
    {
        const string GlyphAdd = "";
        const string GlyphBoard = "";
        const string GlyphClose = "";

        // The groups of the list, top to bottom.
        static readonly int[] GroupOrder = { NoteStatus.Doing, NoteStatus.ToDo, NoteStatus.Done, NoteStatus.Archive };

        readonly NotesApp app;
        readonly Panel header = new Panel();
        readonly Label title = new Label();
        readonly RowList list = new RowList();
        readonly Label footer = new Label();
        readonly List<NoteForm> rows = new List<NoteForm>();
        readonly ContextMenuStrip rowMenu = new ContextMenuStrip();
        readonly ToolStripMenuItem closeItem = new ToolStripMenuItem("Close");
        readonly ToolStripMenuItem tagsItem = new ToolStripMenuItem("Tags");
        readonly ToolStripMenuItem reminderItem = new ToolStripMenuItem("Reminder");
        readonly ToolTip tips = new ToolTip();
        readonly Font iconFont = new Font("Segoe MDL2 Assets", 9.5f);
        readonly Font titleFont = new Font("Segoe UI Semibold", 9f);
        readonly Font rowFont = new Font("Segoe UI", 9.5f);
        readonly Font rowOpenFont = new Font("Segoe UI Semibold", 9.5f);
        readonly Font rowDoneFont = new Font("Segoe UI", 9.5f, FontStyle.Strikeout);
        readonly Font smallFont = new Font("Segoe UI", 8.25f);

        bool showArchived;
        int archivedCount;
        NoteForm menuTarget;
        int pressIndex = -1;   // row under the mouse when the left button went down
        Point pressPoint;
        bool dragging;
        int insertAt = -1;     // while dragging: the row the dragged one would be placed before
        bool insertAtGroupEnd; // ...or, when true, after row insertAt - 1 (the last of its group)
        bool loaded;
        bool closingForReal;

        public NotesListForm(NotesApp app, Rectangle savedBounds, bool showArchived)
        {
            this.app = app;
            this.showArchived = showArchived;

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Text = "StayFocus Notes - List";
            MinimumSize = new Size(Ui.S(200), Ui.S(160));
            MaximumSize = new Size(Ui.S(900), Ui.S(1600));
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);

            if (savedBounds.Width > 0 && savedBounds.Height > 0)
            {
                Bounds = new Rectangle(savedBounds.X, savedBounds.Y,
                    Math.Min(Math.Max(savedBounds.Width, MinimumSize.Width), MaximumSize.Width),
                    Math.Min(Math.Max(savedBounds.Height, MinimumSize.Height), MaximumSize.Height));
            }
            else
            {
                // First time: top-left of the main screen (new notes open at the top-right).
                Rectangle area = Screen.PrimaryScreen.WorkingArea;
                Bounds = new Rectangle(area.Left + Ui.S(32), area.Top + Ui.S(64), Ui.S(290), Ui.S(420));
            }

            int width = ClientSize.Width, bar = Ui.S(30), cell = Ui.S(28), edge = Ui.S(5);

            header.SetBounds(0, 0, width, bar);
            header.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            header.MouseDown += OnHeaderMouseDown;
            Controls.Add(header);

            title.AutoSize = false;
            title.Font = titleFont;
            title.TextAlign = ContentAlignment.MiddleLeft;
            title.UseMnemonic = false;
            title.SetBounds(Ui.S(10), 0, width - 3 * cell - Ui.S(10), bar);
            title.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            title.MouseDown += OnHeaderMouseDown;
            header.Controls.Add(title);

            AddButton(GlyphClose, "Hide this list (bring it back from the tray menu)", width - cell, cell,
                delegate { this.app.SetListOnDesktop(false); });
            AddButton(GlyphBoard, "Open the backlog board", width - 2 * cell, cell, delegate { this.app.ShowBacklog(); });
            AddButton(GlyphAdd, "New note", width - 3 * cell, cell, delegate { this.app.NewNote(null); });

            int footerHeight = Ui.S(22);
            footer.AutoSize = false;
            footer.Font = smallFont;
            footer.TextAlign = ContentAlignment.MiddleLeft;
            footer.UseMnemonic = false;
            footer.SetBounds(edge + Ui.S(5), ClientSize.Height - edge - footerHeight, width - 2 * edge - Ui.S(18), footerHeight);
            footer.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            footer.Click += delegate
            {
                if (archivedCount == 0 && !this.showArchived) return;
                this.showArchived = !this.showArchived;
                this.app.ListShowArchivedChanged(this.showArchived);
                Rebuild();
            };
            Controls.Add(footer);

            // A margin is left around the list so the window edges can be grabbed to resize it.
            list.BorderStyle = BorderStyle.None;
            list.DrawMode = DrawMode.OwnerDrawFixed;
            list.ItemHeight = Ui.S(30);
            list.IntegralHeight = false;
            list.SetBounds(edge, bar + Ui.S(4), width - 2 * edge, footer.Top - bar - Ui.S(6));
            list.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            list.DrawItem += DrawRow;
            list.MouseDown += OnListMouseDown;
            list.MouseMove += OnListMouseMove;
            list.MouseUp += OnListMouseUp;
            list.KeyDown += OnListKeyDown;
            Controls.Add(list);

            BuildRowMenu();
            ApplyTheme();
            loaded = true;
        }

        // ----- window behavior (same family as a note: no frame, not in Alt+Tab, on top) -----

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST;
                if (app == null || !app.HideFromCapture) cp.ClassStyle |= Native.CS_DROPSHADOW;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Ui.ApplyCapturePrivacy(this, app.HideFromCapture);
        }

        public void CaptureSettingChanged()
        {
            if (IsHandleCreated) RecreateHandle();
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != Native.WM_NCHITTEST || (int)m.Result != Native.HTCLIENT) return;

            int packed = unchecked((int)m.LParam.ToInt64());
            Point p = PointToClient(new Point(unchecked((short)packed), unchecked((short)(packed >> 16))));
            int grip = Ui.S(6);
            bool left = p.X < grip;
            bool right = p.X >= ClientSize.Width - grip;
            bool bottom = p.Y >= ClientSize.Height - grip;

            if (bottom && right) m.Result = (IntPtr)Native.HTBOTTOMRIGHT;
            else if (bottom && left) m.Result = (IntPtr)Native.HTBOTTOMLEFT;
            else if (bottom) m.Result = (IntPtr)Native.HTBOTTOM;
            else if (right) m.Result = (IntPtr)Native.HTRIGHT;
            else if (left) m.Result = (IntPtr)Native.HTLEFT;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int w = ClientSize.Width, h = ClientSize.Height;
            using (Pen edge = new Pen(Ui.FieldEdge))
            {
                e.Graphics.DrawRectangle(edge, 0, 0, w - 1, h - 1);
                int step = Ui.S(4);
                for (int i = 1; i <= 3; i++)
                    e.Graphics.DrawLine(edge, w - 3 - i * step, h - 4, w - 4, h - 3 - i * step);
            }
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            RememberBounds();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            RememberBounds();
        }

        void RememberBounds()
        {
            if (loaded && WindowState == FormWindowState.Normal) app.ListMoved(Bounds);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Alt+F4 hides the notes and the list; the app keeps running in the tray.
            if (!closingForReal && !app.Exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                app.HideNotes();
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                tips.Dispose();
                rowMenu.Dispose();
                iconFont.Dispose();
                titleFont.Dispose();
                rowFont.Dispose();
                rowOpenFont.Dispose();
                rowDoneFont.Dispose();
                smallFont.Dispose();
            }
            base.Dispose(disposing);
        }

        // ----- used by NotesApp -----

        public void CloseForReal()
        {
            closingForReal = true;
            Close();
        }

        public void RaiseToTop()
        {
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        /// <summary>Brings the list back if its saved position is on a monitor that is no longer there.</summary>
        public void EnsureOnScreen()
        {
            Rectangle titleStrip = new Rectangle(Left, Top, Width, Ui.S(30));
            foreach (Screen screen in Screen.AllScreens)
                if (screen.WorkingArea.IntersectsWith(titleStrip)) return;

            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(area.Left + Ui.S(32), area.Top + Ui.S(64));
        }

        public void ApplyTheme()
        {
            BackColor = Ui.Window;
            header.BackColor = Ui.Panel;
            title.ForeColor = Ui.Heading;
            foreach (Control child in header.Controls) child.ForeColor = Ui.Heading;
            list.BackColor = Ui.Window;
            footer.ForeColor = Ui.Faint;
            Ui.DarkScrollBars(list);
            list.Invalidate();
            Invalidate();
        }

        /// <summary>
        /// Fills the list from the notes: Doing first, then To do, Done and (if asked) Archive, each group in the
        /// user's order. Keeps the selection and the scroll position.
        /// </summary>
        public void Rebuild()
        {
            NoteForm selected = list.SelectedIndex >= 0 && list.SelectedIndex < rows.Count ? rows[list.SelectedIndex] : null;
            int top = list.TopIndex;

            rows.Clear();
            archivedCount = 0;
            foreach (int group in GroupOrder)
            {
                foreach (NoteForm note in app.Notes)
                {
                    if (NoteStatus.Clamp(note.Data.Status) != group) continue;
                    if (group == NoteStatus.Archive)
                    {
                        archivedCount++;
                        if (!showArchived) continue;
                    }
                    rows.Add(note);
                }
            }

            list.BeginUpdate();
            list.Items.Clear();
            for (int i = 0; i < rows.Count; i++) list.Items.Add(i);
            int keep = selected == null ? -1 : rows.IndexOf(selected);
            if (keep >= 0) list.SelectedIndex = keep;
            if (rows.Count > 0) list.TopIndex = Math.Min(top, rows.Count - 1);
            list.EndUpdate();

            title.Text = "Notes   " + rows.Count;
            if (app.Notes.Count == 0) footer.Text = "No note yet. Click + to write one.";
            else if (showArchived) footer.Text = "Hide archived notes";
            else if (archivedCount > 0) footer.Text = "Show archived notes (" + archivedCount + ")";
            else footer.Text = "";
            bool clickable = showArchived || archivedCount > 0;
            footer.Cursor = clickable ? Cursors.Hand : Cursors.Default;
        }

        // ----- header -----

        void AddButton(string glyph, string tip, int x, int width, EventHandler onClick)
        {
            HeaderButton button = new HeaderButton();
            button.AutoSize = false;
            button.UseMnemonic = false;
            button.Text = glyph;
            button.Font = iconFont;
            button.TextAlign = ContentAlignment.MiddleCenter;
            button.BackColor = Color.Transparent;
            button.Cursor = Cursors.Hand;
            button.SetBounds(x, 0, width, header.Height);
            button.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            button.MouseEnter += delegate { button.BackColor = Ui.Hover(header.BackColor); };
            button.MouseLeave += delegate { button.BackColor = Color.Transparent; };
            button.DragStarted += delegate
            {
                button.BackColor = Color.Transparent;
                StartMove();
            };
            button.Click += onClick;
            tips.SetToolTip(button, tip);
            header.Controls.Add(button);
        }

        void OnHeaderMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) StartMove();
        }

        void StartMove()
        {
            Native.ReleaseCapture();
            Native.SendMessage(Handle, Native.WM_NCLBUTTONDOWN, (IntPtr)Native.HTCAPTION, IntPtr.Zero);
        }

        // ----- rows: click opens, drag reorders inside the group -----

        /// <summary>First row of the status group that contains the given row, and the row just after its last one.</summary>
        void GroupRange(int index, out int start, out int end)
        {
            int status = NoteStatus.Clamp(rows[index].Data.Status);
            start = index;
            while (start > 0 && NoteStatus.Clamp(rows[start - 1].Data.Status) == status) start--;
            end = index + 1;
            while (end < rows.Count && NoteStatus.Clamp(rows[end].Data.Status) == status) end++;
        }

        void OnListMouseDown(object sender, MouseEventArgs e)
        {
            int index = RowAt(e.Location);
            if (e.Button == MouseButtons.Left)
            {
                pressIndex = index;
                pressPoint = e.Location;
                dragging = false;
            }
            else if (e.Button == MouseButtons.Right && index >= 0)
            {
                list.SelectedIndex = index;
                menuTarget = rows[index];
                rowMenu.Show(list, e.Location);
            }
        }

        void OnListMouseMove(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || pressIndex < 0 || pressIndex >= rows.Count) return;
            if (!dragging)
            {
                Size slack = SystemInformation.DragSize;
                if (Math.Abs(e.X - pressPoint.X) <= slack.Width && Math.Abs(e.Y - pressPoint.Y) <= slack.Height) return;
                dragging = true;
                list.Cursor = Cursors.SizeNS;
            }

            // Scroll when the mouse is past the top or the bottom of the list.
            if (e.Y < 0 && list.TopIndex > 0) list.TopIndex--;
            else if (e.Y >= list.ClientSize.Height && list.TopIndex < rows.Count - 1) list.TopIndex++;

            int y = Math.Max(0, Math.Min(list.ClientSize.Height - 1, e.Y));
            int row = list.TopIndex + y / list.ItemHeight;
            bool lowerHalf = y % list.ItemHeight >= list.ItemHeight / 2;
            int target = row + (lowerHalf ? 1 : 0);

            // A line only moves among the lines of its own status; the status itself is changed from the right-click menu.
            int groupStart, groupEnd;
            GroupRange(pressIndex, out groupStart, out groupEnd);
            target = Math.Max(groupStart, Math.Min(groupEnd, target));
            if (target != insertAt)
            {
                insertAt = target;
                insertAtGroupEnd = target == groupEnd;
                list.Invalidate();
            }
        }

        void OnListMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            int from = pressIndex;
            int to = insertAt;
            bool wasDragging = dragging;
            pressIndex = -1;
            insertAt = -1;
            dragging = false;
            list.Cursor = Cursors.Default;
            if (from < 0 || from >= rows.Count) return;

            if (!wasDragging)
            {
                if (RowAt(e.Location) == from) app.OpenNote(rows[from]);
                return;
            }
            list.Invalidate();
            if (to < 0 || to == from || to == from + 1) return; // dropped where it was

            int groupStart, groupEnd;
            GroupRange(from, out groupStart, out groupEnd);
            NoteForm moved = rows[from];
            if (to < groupEnd) app.MoveNote(moved, rows[to], false);
            else app.MoveNote(moved, rows[groupEnd - 1], true);
            SelectRow(moved);
        }

        void OnListKeyDown(object sender, KeyEventArgs e)
        {
            int index = list.SelectedIndex;
            if (index < 0 || index >= rows.Count) return;
            if (e.KeyCode == Keys.Enter)
            {
                app.OpenNote(rows[index]);
                e.Handled = true;
            }
            else if (e.Alt && e.KeyCode == Keys.Up)
            {
                MoveRow(index, -1);
                e.Handled = true;
            }
            else if (e.Alt && e.KeyCode == Keys.Down)
            {
                MoveRow(index, 1);
                e.Handled = true;
            }
        }

        /// <summary>Moves a row one place up (-1) or down (+1), staying inside its status group.</summary>
        void MoveRow(int index, int by)
        {
            if (index < 0 || index >= rows.Count) return;
            int groupStart, groupEnd;
            GroupRange(index, out groupStart, out groupEnd);
            int target = index + by;
            if (target < groupStart || target >= groupEnd) return;
            NoteForm moved = rows[index];
            app.MoveNote(moved, rows[target], by > 0);
            SelectRow(moved);
        }

        void SelectRow(NoteForm note)
        {
            int index = rows.IndexOf(note);
            if (index >= 0) list.SelectedIndex = index;
        }

        int RowAt(Point p)
        {
            int index = list.IndexFromPoint(p);
            return index >= 0 && index < rows.Count ? index : -1;
        }

        void BuildRowMenu()
        {
            rowMenu.Items.Add(new ToolStripMenuItem("Open", null, delegate { if (menuTarget != null) app.OpenNote(menuTarget); }));
            closeItem.Click += delegate { if (menuTarget != null) app.CloseNote(menuTarget); };
            rowMenu.Items.Add(closeItem);
            rowMenu.Items.Add(new ToolStripSeparator());
            for (int i = 0; i < NoteStatus.Names.Length; i++)
            {
                int status = i;
                ToolStripMenuItem move = new ToolStripMenuItem("Move to " + NoteStatus.Names[i], null,
                    delegate { if (menuTarget != null) app.SetStatus(menuTarget, status); });
                move.Tag = status;
                rowMenu.Items.Add(move);
            }
            rowMenu.Items.Add(new ToolStripSeparator());
            rowMenu.Items.Add(new ToolStripMenuItem("Move up", null, delegate { MoveRow(rows.IndexOf(menuTarget), -1); }));
            rowMenu.Items.Add(new ToolStripMenuItem("Move down", null, delegate { MoveRow(rows.IndexOf(menuTarget), 1); }));
            rowMenu.Items.Add(new ToolStripMenuItem("Move to the top", null, delegate
            {
                int index = rows.IndexOf(menuTarget);
                if (index < 0) return;
                int groupStart, groupEnd;
                GroupRange(index, out groupStart, out groupEnd);
                if (index == groupStart) return;
                NoteForm moved = menuTarget;
                app.MoveNote(moved, rows[groupStart], false);
                SelectRow(moved);
            }));
            rowMenu.Items.Add(new ToolStripSeparator());
            rowMenu.Items.Add(tagsItem);
            rowMenu.Items.Add(reminderItem);
            rowMenu.Items.Add(new ToolStripSeparator());
            rowMenu.Items.Add(new ToolStripMenuItem("Delete (to the trash)", null,
                delegate { if (menuTarget != null) app.DeleteNote(menuTarget); }));

            rowMenu.Opening += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                if (menuTarget == null || !app.Notes.Contains(menuTarget))
                {
                    e.Cancel = true;
                    return;
                }
                closeItem.Enabled = menuTarget.Data.Open;
                app.FillTagMenu(tagsItem.DropDownItems, menuTarget, this);
                app.FillReminderMenu(reminderItem.DropDownItems, menuTarget, this);
                foreach (ToolStripItem item in rowMenu.Items)
                    if (item.Tag is int) item.Enabled = (int)item.Tag != NoteStatus.Clamp(menuTarget.Data.Status);
            };
        }

        void DrawRow(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= rows.Count) return;
            NoteData data = rows[e.Index].Data;
            Rectangle r = e.Bounds;
            Graphics g = e.Graphics;
            int status = NoteStatus.Clamp(data.Status);
            bool selected = (e.State & DrawItemState.Selected) != 0;

            using (SolidBrush back = new SolidBrush(selected ? Ui.Selection : Ui.Window)) g.FillRectangle(back, r);
            using (SolidBrush stripe = new SolidBrush(Ui.HeaderColors[Ui.ClampColor(data.Color)]))
                g.FillRectangle(stripe, r.Left + Ui.S(4), r.Top + Ui.S(5), Ui.S(4), r.Height - Ui.S(10));

            // A thin line where a new status group starts.
            if (e.Index > 0 && NoteStatus.Clamp(rows[e.Index - 1].Data.Status) != status)
                using (Pen rule = new Pen(Ui.FieldEdge)) g.DrawLine(rule, r.Left + Ui.S(4), r.Top, r.Right - Ui.S(4), r.Top);

            // Right side: reminder clock and status. Left: the first line of the note, in bold while the note is open.
            string badge = NoteStatus.Names[status];
            DateTime remindAt;
            bool hasReminder = Store.TryParseTime(data.RemindAt, out remindAt);
            if (hasReminder) badge = Reminder.Clock + " " + badge;
            const TextFormatFlags oneLine = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
                | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            int badgeWidth = TextRenderer.MeasureText(g, badge, smallFont, Size.Empty, TextFormatFlags.NoPrefix).Width;
            Color badgeColor = hasReminder && remindAt <= DateTime.Now ? Ui.Alert : (status == NoteStatus.Doing ? Ui.WindowText : Ui.Faint);
            TextRenderer.DrawText(g, badge, smallFont, new Rectangle(r.Right - badgeWidth - Ui.S(6), r.Top, badgeWidth, r.Height),
                badgeColor, oneLine | TextFormatFlags.Right);

            string text = SearchForm.FirstLine(data.Text ?? "");
            bool empty = text.Length == 0;
            bool closed = NoteStatus.IsClosed(status);
            Font font = status == NoteStatus.Done ? rowDoneFont : (data.Open ? rowOpenFont : rowFont);
            int left = r.Left + Ui.S(14);
            TextRenderer.DrawText(g, empty ? "(empty note)" : text, font,
                new Rectangle(left, r.Top, Math.Max(0, r.Right - badgeWidth - Ui.S(14) - left), r.Height),
                empty || closed ? Ui.Faint : Ui.WindowText, oneLine | TextFormatFlags.Left);

            // While a row is dragged, a line shows where it would land.
            if (dragging && insertAt >= 0)
            {
                int lineY = -1;
                if (!insertAtGroupEnd && insertAt == e.Index) lineY = r.Top;
                else if (insertAtGroupEnd && insertAt == e.Index + 1) lineY = r.Bottom - 2;
                if (lineY >= 0)
                    using (SolidBrush line = new SolidBrush(Ui.WindowText)) g.FillRectangle(line, r.Left + Ui.S(2), lineY, r.Width - Ui.S(4), 2);
            }
        }
    }
}
