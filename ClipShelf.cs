using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ClipShelf {
    sealed class Entry {
        public string Path;
        public long Bytes;
        public DateTime Utc;
        public bool Picture { get { return System.IO.Path.GetExtension(Path) == ".png"; } }
        public DateTime Local { get { return Utc.ToLocalTime(); } }
    }

    sealed class Archive {
        public string Folder { get; private set; }
        readonly string locationFile;
        public static Archive Open(string root) {
            string file = Path.Combine(root, "location.ini");
            string folder = File.Exists(file) ? File.ReadAllText(file) : Path.Combine(root, "History");
            return new Archive(folder, file);
        }
        public readonly List<Entry> Items = new List<Entry>();
        public Archive(string folder, string locationFile) {
            this.locationFile = locationFile;
            Folder = folder;
            Directory.CreateDirectory(folder);
            foreach (string path in Directory.GetFiles(folder)) {
                string name = Path.GetFileNameWithoutExtension(path);
                string ext = Path.GetExtension(path);
                long ticks;
                if ((ext == ".txt" || ext == ".png") && name.Length > 19 &&
                    long.TryParse(name.Substring(0, 19), out ticks) && ticks <= DateTime.MaxValue.Ticks && ticks >= 0)
                    Items.Add(new Entry { Path = path, Bytes = new FileInfo(path).Length, Utc = new DateTime(ticks, DateTimeKind.Utc) });
            }
            Items.Sort((a,b) => b.Utc.CompareTo(a.Utc));
        }
        public void Save(bool picture, Action<Stream> write) {
            DateTime now = DateTime.UtcNow;
            string path = Path.Combine(Folder, now.Ticks.ToString("D19") + "-" + Guid.NewGuid().ToString("N") + (picture ? ".png" : ".txt"));
            string temp = path + ".tmp";
            try {
                using (var stream = File.Create(temp)) write(stream);
                File.Move(temp, path);
                Items.Insert(0, new Entry { Path = path, Bytes = new FileInfo(path).Length, Utc = now });
            } finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        public void Delete(IEnumerable<Entry> entries) {
            foreach (Entry e in entries.ToList()) { File.Delete(e.Path); Items.Remove(e); }
        }
        public string Settings { get { return Path.Combine(Folder, "limit.ini"); } }
        public int Relocate(string target) {
            target = Path.GetFullPath(target);
            if (String.Equals(target, Folder, StringComparison.OrdinalIgnoreCase)) return 0;
            Directory.CreateDirectory(target);
            if (Directory.EnumerateFileSystemEntries(target).Any())
                throw new IOException("请新建或选择一个空文件夹，避免与已有文件混合。");
            var sources = Items.Select(e => e.Path).ToList();
            sources.AddRange(new[] { Settings, Path.Combine(Folder, "shortcut.ini") }.Where(File.Exists));
            var created = new List<string>();
            string temp = locationFile + "." + Guid.NewGuid().ToString("N");
            // Publish the new location only after every file has been copied.
            try {
                foreach (string source in sources) {
                    string dest = Path.Combine(target, Path.GetFileName(source));
                    using (var input = File.OpenRead(source))
                    using (var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write)) {
                        created.Add(dest);
                        input.CopyTo(output);
                        output.Flush(true);
                    }
                }
                File.WriteAllText(temp, target);
                if (File.Exists(locationFile)) File.Replace(temp, locationFile, null);
                else File.Move(temp, locationFile);
            } catch {
                created.Add(temp);
                RemoveCopies(created);
                throw;
            }
            Folder = target;
            foreach (var item in Items) item.Path = Path.Combine(target, Path.GetFileName(item.Path));
            return RemoveCopies(sources);
        }
        static int RemoveCopies(IEnumerable<string> paths) {
            int remaining = 0;
            foreach (string path in paths) {
                try { File.Delete(path); }
                catch (IOException) { remaining++; }
                catch (UnauthorizedAccessException) { remaining++; }
            }
            return remaining;
        }
    }

    static class Native {
        [DllImport("user32.dll")] public static extern bool AddClipboardFormatListener(IntPtr h);
        [DllImport("user32.dll")] public static extern bool RemoveClipboardFormatListener(IntPtr h);
        [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll")] public static extern int CountClipboardFormats();
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint key);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] public static extern uint RegisterWindowMessage(string name);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern IntPtr GetClipboardOwner();
    }

    sealed class Preview : IDisposable {
        public Entry Entry;
        public string Caption, Info;
        public Bitmap Thumb;
        public void Dispose() { if (Thumb != null) Thumb.Dispose(); }
        public static Preview Read(Entry e) {
            var p = new Preview { Entry = e };
            string detail;
            if (e.Picture) {
                using (var img = Image.FromFile(e.Path)) {
                    double scale = Math.Min(1, Math.Min(106.0/img.Width, 60.0/img.Height));
                    p.Thumb = new Bitmap(img, Math.Max(1,(int)(img.Width*scale)), Math.Max(1,(int)(img.Height*scale)));
                    detail = img.Width + " × " + img.Height;
                }
                p.Caption = "图片";
            } else {
                using (var reader = File.OpenText(e.Path)) {
                    char[] buffer = new char[360];
                    int count = reader.ReadBlock(buffer, 0, buffer.Length);
                    p.Caption = new string(buffer, 0, count).Replace('\r',' ').Replace('\n',' ').Replace('\t',' ').Trim();
                    if (p.Caption.Length == 0) p.Caption = "（空白文字）";
                }
                detail = "文字";
            }
            p.Info = e.Local.ToString("yyyy-MM-dd  HH:mm:ss") + "     ·     " + detail;
            return p;
        }
    }

    sealed class ShortcutBox : TextBox {
        internal const Keys DefaultShortcut = Keys.Control | Keys.Alt | Keys.V;
        public Keys Shortcut { get; private set; }
        public ShortcutBox(Keys shortcut) {
            ReadOnly = true;
            ShortcutsEnabled = false;
            AccessibleName = "唤起历史记录的快捷键";
            Shortcut = shortcut;
            Text = Describe(shortcut);
        }
        internal static bool Valid(Keys shortcut) {
            Keys key = shortcut & Keys.KeyCode;
            Keys mods = shortcut & Keys.Modifiers;
            bool supported = (key >= Keys.A && key <= Keys.Z) || (key >= Keys.D0 && key <= Keys.D9)
                || (key >= Keys.F1 && key <= Keys.F11);
            return supported && mods != Keys.None && (mods & ~(Keys.Control | Keys.Alt | Keys.Shift)) == 0;
        }
        internal static string Describe(Keys shortcut) {
            var parts = new List<string>();
            if ((shortcut & Keys.Control) != 0) parts.Add("Ctrl");
            if ((shortcut & Keys.Alt) != 0) parts.Add("Alt");
            if ((shortcut & Keys.Shift) != 0) parts.Add("Shift");
            Keys key = shortcut & Keys.KeyCode;
            parts.Add(key >= Keys.D0 && key <= Keys.D9 ? ((int)key - (int)Keys.D0).ToString() : key.ToString());
            return string.Join(" + ", parts);
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData) {
            if (Valid(keyData)) {
                Shortcut = keyData;
                Text = Describe(keyData);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
    sealed class Gallery : Form {
        readonly List<Entry> images;
        readonly PictureBox picture = new PictureBox { Dock = DockStyle.Fill };
        readonly Button previous = new Button { Text = "← 上一张", Dock = DockStyle.Left, Width = 100 };
        readonly Button next = new Button { Text = "下一张 →", Dock = DockStyle.Right, Width = 100 };
        readonly Label info = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
        int index;
        Point? drag;
        public Gallery(List<Entry> pictures, Entry selected, Rectangle area) {
            images = pictures;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.FromArgb(36, 40, 43);
            ClientSize = new Size(Math.Min(960, area.Width * 85 / 100), Math.Min(680, area.Height * 80 / 100));
            MinimumSize = new Size(400, 230);
            var bar = new Panel { Dock = DockStyle.Bottom, Height = 40, BackColor = SystemColors.Control };
            bar.Controls.AddRange(new Control[] { info, previous, next });
            Controls.Add(picture);
            Controls.Add(bar);
            previous.Click += delegate { ShowImage(index - 1); };
            next.Click += delegate { ShowImage(index + 1); };
            picture.Resize += delegate { FitImage(); };
            picture.MouseDown += delegate(object sender, MouseEventArgs e) {
                if (e.Button == MouseButtons.Left) drag = e.Location;
            };
            picture.MouseUp += delegate(object sender, MouseEventArgs e) {
                if (e.Button != MouseButtons.Left || !drag.HasValue) return;
                int dx = e.X - drag.Value.X, dy = e.Y - drag.Value.Y;
                drag = null;
                if (Math.Abs(dx) >= 40 && Math.Abs(dx) > Math.Abs(dy))
                    ShowImage(index + (dx < 0 ? 1 : -1));
            };
            ShowImage(images.IndexOf(selected));
        }
        void FitImage() {
            var img = picture.Image;
            if (img != null) picture.SizeMode = img.Width <= picture.Width && img.Height <= picture.Height
                ? PictureBoxSizeMode.CenterImage : PictureBoxSizeMode.Zoom;
        }
        void ShowImage(int position) {
            if (position < 0 || position >= images.Count) return;
            index = position;
            previous.Enabled = index > 0;
            next.Enabled = index + 1 < images.Count;
            info.Text = (index + 1) + " / " + images.Count;
            var old = picture.Image;
            picture.Image = null;
            if (old != null) old.Dispose();
            try {
                var img = Image.FromFile(images[index].Path);
                picture.Image = img;
                FitImage();
                Text = "查看图片  ·  " + img.Width + " × " + img.Height + "  ·  " + images[index].Local.ToString("yyyy-MM-dd HH:mm:ss");
            } catch (Exception ex) {
                Text = "无法读取图片 · " + ex.Message;
            }
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys key) {
            if (key == Keys.Escape) Close();
            else if (key == Keys.Left) ShowImage(index - 1);
            else if (key == Keys.Right) ShowImage(index + 1);
            else return base.ProcessCmdKey(ref msg, key);
            return true;
        }
        protected override void Dispose(bool disposing) {
            if (disposing && picture.Image != null) {
                picture.Image.Dispose();
                picture.Image = null;
            }
            base.Dispose(disposing);
        }
    }
    sealed class Shelf : Form {
        readonly Archive archive;
        readonly ListBox list = new ListBox();
        readonly TextBox search = new TextBox { Dock = DockStyle.Fill, AccessibleName = "搜索文字记录" };
        readonly Button resetSearch = new Button { Text = "×", AccessibleName = "清空搜索", Dock = DockStyle.Right, Width = 30 };
        Dictionary<Entry,string> matches;
        CancellationTokenSource pendingSearch;
        readonly ComboBox scope = new ComboBox();
        readonly DateTimePicker date = new DateTimePicker();
        readonly NumericUpDown limit = new NumericUpDown();
        readonly RadioButton allTypes = new RadioButton { Text = "全部", Checked = true };
        readonly RadioButton textOnly = new RadioButton { Text = "文字" };
        readonly RadioButton picturesOnly = new RadioButton { Text = "图片" };
        readonly Label status = new Label();
        readonly Label current = new Label {
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
            UseMnemonic = false, Text = "正在读取…", AccessibleName = "当前剪贴板内容"
        };
        readonly PictureBox currentImage = new PictureBox {
            Dock = DockStyle.Left, Width = 100, SizeMode = PictureBoxSizeMode.CenterImage, Visible = false
        };
        readonly Label usage = new Label { Dock = DockStyle.Left, Width = 165, TextAlign = ContentAlignment.MiddleLeft };
        readonly TextBox location = new TextBox { ReadOnly = true, Dock = DockStyle.Fill, AccessibleName = "历史存储位置" };
        readonly Label count = new Label();
        readonly Label empty = new Label();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly System.Windows.Forms.Timer retry = new System.Windows.Forms.Timer { Interval = 85 };
        readonly Font titleFont = new Font("Microsoft YaHei UI", 16, FontStyle.Bold);
        readonly Font metaFont = new Font("Microsoft YaHei UI", 9);
        static readonly Color ink = Color.FromArgb(29,47,52), muted = Color.FromArgb(82,104,108);
        bool exiting, hotkey, listener;
        Keys shortcut = ShortcutBox.DefaultShortcut;
        int hotkeyId = 1;
        string ShortcutPath { get { return Path.Combine(archive.Folder, "shortcut.ini"); } }
        uint handled;
        int attempts, page;
        readonly Button prev = new Button(), next = new Button();
        public Shelf(Archive storage) {
            archive = storage;
            int saved;
            if (File.Exists(ShortcutPath) && int.TryParse(File.ReadAllText(ShortcutPath), out saved) && ShortcutBox.Valid((Keys)saved))
                shortcut = (Keys)saved;
            Text = "剪贴收藏夹"; Font = new Font("Microsoft YaHei UI", 10);
            BackColor = Color.FromArgb(246,248,247); ForeColor = ink;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(730, 642); MinimumSize = new Size(700, 460);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), RowCount = 6, ColumnCount = 1 };
            foreach (int height in new[]{54,60,48,0,46,38}) layout.RowStyles.Add(height == 0 ? new RowStyle(SizeType.Percent,100) : new RowStyle(SizeType.Absolute,height));
            Controls.Add(layout);
            var head = new Panel { Dock = DockStyle.Fill };
            var heading = new Label { Text = Text, Font = titleFont, AutoSize = true, Location = new Point(0,5) };
            var clear = new Button { Text = "清除历史…", Dock = DockStyle.Right, Width = 110 };
            clear.Click += delegate { ClearHistory(); }; var settings = new Button { Text = "快捷键设置", Dock = DockStyle.Right, Width = 110 };
            settings.Click += delegate { EditShortcut(); };
            var searchBar = new Panel { Dock = DockStyle.Fill, Padding = new Padding(156, 10, 14, 9) };
            var searchLabel = new Label { Text = "搜索", Width = 46, Dock = DockStyle.Left, TextAlign = ContentAlignment.MiddleLeft };
            searchBar.Controls.Add(search);
            searchBar.Controls.Add(resetSearch);
            searchBar.Controls.Add(searchLabel);
            resetSearch.Enabled = false;
            resetSearch.Click += delegate { search.Clear(); search.Focus(); };
            search.TextChanged += delegate { page = 0; RunSearch(); };
            searchBar.Controls.Add(heading);
            head.Controls.Add(searchBar);
            head.Controls.Add(settings); head.Controls.Add(clear); layout.Controls.Add(head,0,0);
            var clipboardBar = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 5, 12, 5),
                BackColor = Color.FromArgb(224, 242, 236) };
            var caption = new Label { Text = "当前剪贴板", ForeColor = Color.FromArgb(15, 105, 88),
                Dock = DockStyle.Left, Width = 94, TextAlign = ContentAlignment.MiddleLeft };
            clipboardBar.Controls.AddRange(new Control[] { current, currentImage, caption });
            layout.Controls.Add(clipboardBar, 0, 1);
            var filters = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(0,7,0,0), WrapContents = false };
            scope.DropDownStyle = ComboBoxStyle.DropDownList; scope.Width = 104;
            scope.Items.AddRange(new object[]{"全部日期","指定日期"}); scope.SelectedIndex = 0;
            date.Format = DateTimePickerFormat.Custom; date.CustomFormat = "yyyy-MM-dd"; date.Width = 137; date.Enabled = false;
            limit.Minimum = 1; limit.Maximum = 200; limit.Width = 66;
            int n; limit.Value = File.Exists(archive.Settings) && int.TryParse(File.ReadAllText(archive.Settings),out n) && n >= 1 && n <= 200 ? n : 20;
            filters.Controls.Add(scope); filters.Controls.Add(date);
            filters.Controls.Add(new Label {Text="每页条数", AutoSize=true, Margin=new Padding(18,6,4,0)}); filters.Controls.Add(limit);
            foreach (var button in new[] { allTypes, textOnly, picturesOnly }) {
                button.Appearance = Appearance.Button;
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = Color.FromArgb(195, 210, 206);
                button.FlatAppearance.CheckedBackColor = Color.FromArgb(204, 238, 230);
                button.BackColor = Color.White;
                button.TextAlign = ContentAlignment.MiddleCenter;
                button.Size = new Size(56, 30);
                button.Margin = new Padding(button == allTypes ? 14 : 2, 1, 0, 0);
                filters.Controls.Add(button);
                button.CheckedChanged += delegate {
                    if (!button.Checked) return;
                    page = 0;
                    status.Text = "";
                    RefreshRows();
                };
            }
            layout.Controls.Add(filters,0,2);
            list.Dock = DockStyle.Fill; list.DrawMode = DrawMode.OwnerDrawFixed; list.ItemHeight = 76;
            list.BorderStyle = BorderStyle.None; list.IntegralHeight = false; list.DrawItem += Draw;
            list.MouseClick += RowClicked;
            list.MouseUp += PreviewPicture;
            list.Resize += delegate { list.Invalidate(); };
            list.KeyDown += delegate(object o, KeyEventArgs a) { if (a.KeyCode == Keys.Enter) {a.SuppressKeyPress=true; CopySelected();} };
            var body = new Panel {Dock=DockStyle.Fill, BackColor=Color.White}; body.Controls.Add(list);
            empty.TextAlign = ContentAlignment.MiddleCenter; empty.Dock = DockStyle.Fill; empty.ForeColor = muted;
            body.Controls.Add(empty); layout.Controls.Add(body,0,3);
            var foot = new Panel {Dock=DockStyle.Fill, Padding=new Padding(0,8,0,0)};
            var nav = new FlowLayoutPanel {AutoSize=true, Dock=DockStyle.Right, WrapContents=false};
            prev.Text="上一页"; next.Text="下一页"; prev.AutoSize=next.AutoSize=true;
            count.AutoSize=true; count.UseCompatibleTextRendering = true; count.Margin = new Padding(4,7,4,0);
            nav.Controls.Add(prev); nav.Controls.Add(count); nav.Controls.Add(next);
            status.Dock=DockStyle.Fill; status.TextAlign=ContentAlignment.MiddleLeft; status.AutoEllipsis=true; status.ForeColor=muted;
            foot.Controls.Add(status); foot.Controls.Add(nav); layout.Controls.Add(foot,0,4);
            var storageBar = new Panel { Dock = DockStyle.Fill };
            var change = new Button { Dock = DockStyle.Right, Text = "更改位置…", Width = 105 };
            change.Click += delegate { ChangeFolder(); };
            var pathPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 4, 8, 0) };
            pathPanel.Controls.Add(location);
            storageBar.Controls.AddRange(new Control[] { pathPanel, usage, change });
            layout.Controls.Add(storageBar, 0, 5);
            prev.Click += delegate {page--; RefreshRows();}; next.Click += delegate {page++; RefreshRows();};
            scope.SelectedIndexChanged += delegate { date.Enabled=scope.SelectedIndex==1; page=0; RefreshRows(); };
            date.ValueChanged += delegate {page=0; RefreshRows();};
            limit.ValueChanged += delegate {page=0; RefreshRows(); try {File.WriteAllText(archive.Settings,limit.Value.ToString());} catch(Exception ex){Error(ex);} };
            var menu = new ContextMenuStrip();
            menu.Items.Add("查看历史",null,delegate { Reveal(); });
            menu.Items.Add("退出",null,delegate { exiting=true; Close(); });
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            tray.Icon=Icon; tray.Text=Text; tray.ContextMenuStrip=menu; tray.DoubleClick += delegate { Reveal(); }; tray.Visible=true;
            retry.Tick += delegate {CaptureClipboard();};
            RefreshRows();
        }
        async void RunSearch() {
            if (pendingSearch != null) pendingSearch.Cancel();
            pendingSearch = null;
            resetSearch.Enabled = search.Text.Length > 0;
            string query = search.Text.Trim();
            if (query.Length == 0) {
                matches = null;
                RefreshRows();
                return;
            }
            using (var request = new CancellationTokenSource()) {
                pendingSearch = request;
                matches = new Dictionary<Entry,string>();
                RefreshRows();
                try {
                    await Task.Delay(150, request.Token);
                    var entries = archive.Items.Where(e => !e.Picture).ToArray();
                    var results = await Task.Run(() => FindText(entries, query, request.Token), request.Token);
                    if (request.IsCancellationRequested) return;
                    matches = results;
                    pendingSearch = null;
                    RefreshRows();
                } catch (OperationCanceledException) { }
            }
        }
        static Dictionary<Entry,string> FindText(Entry[] entries, string query, CancellationToken token) {
            var results = new Dictionary<Entry,string>();
            foreach (var entry in entries) {
                token.ThrowIfCancellationRequested();
                string text;
                try { text = File.ReadAllText(entry.Path); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                int index = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (index < 0) continue;
                int start = Math.Max(0, index - 10);
                string excerpt = text.Substring(start, Math.Min(360, text.Length - start));
                results[entry] = (start > 0 ? "…" : "") + excerpt.Replace('\r',' ').Replace('\n',' ').Replace('\t',' ');
            }
            return results;
        }
        IEnumerable<Entry> MatchingType() {
            return archive.Items.Where(e => (matches == null || matches.ContainsKey(e)) &&
                (allTypes.Checked || e.Picture == picturesOnly.Checked));
        }
        IEnumerable<Entry> Filtered() {
            return MatchingType().Where(e => scope.SelectedIndex == 0 || e.Local.Date == date.Value.Date);
        }
        void PreviewPicture(object sender, MouseEventArgs e) {
            if (e.Button != MouseButtons.Right) return;
            int index = list.IndexFromPoint(e.Location);
            if (index < 0) return;
            Entry entry = ((Preview)list.Items[index]).Entry;
            if (!entry.Picture) return;
            list.SelectedIndex = index;
            var images = Filtered().Where(item => item.Picture).ToList();
            using (var viewer = new Gallery(images, entry, Screen.FromControl(this).WorkingArea)) {
                viewer.Icon = Icon;
                viewer.ShowDialog(this);
            }
        }
        static string SizeText(long bytes) {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
            return value.ToString("0.##") + " " + units[unit];
        }
        void UpdateStorage() {
            usage.Text = "历史占用 " + SizeText(archive.Items.Sum(item => item.Bytes));
            location.Text = archive.Folder;
        }
        void ChangeFolder() {
            using (var picker = new FolderBrowserDialog { Description = "选择或新建空文件夹，用于存放剪贴历史", SelectedPath = archive.Folder }) {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                string target = picker.SelectedPath;
                if (String.Equals(target, archive.Folder, StringComparison.OrdinalIgnoreCase)) return;
                string question = "将全部 " + archive.Items.Count + " 条历史和设置迁移到以下位置？\n\n" +
                    target + "\n\n迁移成功后将移除旧位置的对应文件，后续记录保存到新位置。";
                if (MessageBox.Show(this, question, "更改存储位置", MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
                try {
                    UseWaitCursor = true;
                    int remaining = archive.Relocate(target);
                    RunSearch();
                    status.Text = remaining == 0 ? "已迁移全部历史" : "已迁移，旧位置还保留 " + remaining + " 个文件";
                } catch (Exception ex) {
                    MessageBox.Show(this, ex.Message, "更改位置失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                } finally { UseWaitCursor = false; }
            }
        }
        void RefreshRows() {
            UpdateStorage();
            var rows=Filtered().ToList(); int size=(int)limit.Value;
            int pages=Math.Max(1,(rows.Count+size-1)/size);
            page=Math.Max(0,Math.Min(pages-1,page));
            list.BeginUpdate();
            try {
                foreach (Preview p in list.Items) p.Dispose();
                list.Items.Clear();
                foreach (Entry e in rows.Skip(page*size).Take(size)) {
                    try {
                        var preview = Preview.Read(e);
                        if (matches != null) preview.Caption = matches[e];
                        list.Items.Add(preview);
                    }
                    catch(Exception) { list.Items.Add(new Preview {Entry=e,Caption="无法读取记录",Info=e.Local.ToString()}); }
                }
            } finally {list.EndUpdate();}
            prev.Enabled=page>0; next.Enabled=page+1<pages; count.Text = (matches == null ? "" : rows.Count + " 条 · ") + (page+1)+" / "+pages;
            empty.Text = allTypes.Checked
                ? (scope.SelectedIndex == 0 ? "复制文字或图片后，记录会出现在这里。" : "这一天没有记录")
                : "当前范围内没有" + (picturesOnly.Checked ? "图片" : "文字") + "记录";
            if (matches != null) {

                empty.Text = picturesOnly.Checked ? "请选择“全部”或“文字”搜索文字记录" :
                    pendingSearch != null ? "正在搜索…" : "当前范围内没有匹配的文字记录";
            }
            empty.Visible=rows.Count==0; if(empty.Visible) empty.BringToFront();
        }
        Rectangle DeleteBounds(Rectangle row) {
            int pad = Math.Max(8, list.Font.Height / 2);
            int width = list.Font.Height * 3;
            int height = Math.Min(row.Height, list.Font.Height + pad);
            return new Rectangle(row.Right - pad - width, row.Top + (row.Height - height) / 2, width, height);
        }
        void RowClicked(object sender, MouseEventArgs e) {
            if (e.Button != MouseButtons.Left) return;
            int index = list.IndexFromPoint(e.Location);
            if (index < 0) return;
            if (DeleteBounds(list.GetItemRectangle(index)).Contains(e.Location)) {
                var entry = ((Preview)list.Items[index]).Entry;
                try {
                    archive.Delete(new[] { entry });
                    RefreshRows();
                    status.Text = "已删除这条记录";
                } catch (Exception ex) { Error(ex); }
                return;
            }
            list.SelectedIndex = index;
            CopySelected();
        }
        void Draw(object sender, DrawItemEventArgs a) {
            if(a.Index<0 || a.Index>=list.Items.Count)return;
            Preview p=(Preview)list.Items[a.Index];
            Color bg=(a.State & DrawItemState.Selected)!=0 ? Color.FromArgb(220,240,234) : Color.White;
            var r=a.Bounds;
            using(var b=new SolidBrush(bg)) a.Graphics.FillRectangle(b,r);
            int x=r.X+14;
            if(p.Thumb!=null){a.Graphics.DrawImageUnscaled(p.Thumb,x,r.Y+(r.Height-p.Thumb.Height)/2); x+=118;}
            var flags=TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter;
            var delete = DeleteBounds(r);
            using (var brush = new SolidBrush(Color.FromArgb(252, 240, 237))) a.Graphics.FillRectangle(brush, delete);
            TextRenderer.DrawText(a.Graphics, "删除", metaFont, delete, Color.FromArgb(144, 57, 42),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            TextRenderer.DrawText(a.Graphics,p.Caption,Font,new Rectangle(x,r.Y+4,delete.Left-x-10,r.Height/2),ink,flags);
            TextRenderer.DrawText(a.Graphics,p.Info,metaFont,new Rectangle(x,r.Y+r.Height/2,delete.Left-x-10,r.Height/2-4),muted,flags);
            a.Graphics.DrawLine(Pens.Gainsboro,r.Left+12,r.Bottom-1,r.Right-12,r.Bottom-1);
        }
        void Error(Exception ex) {status.Text="操作失败 · "+ex.Message;}
        void CopySelected() {
            var p=list.SelectedItem as Preview; if(p==null)return;
            try {
                var data=new DataObject();
                if(p.Entry.Picture) {
                    using(var png=new MemoryStream(File.ReadAllBytes(p.Entry.Path)))
                    using(var img=new Bitmap(png)) {
                        data.SetData("PNG",false,png); data.SetImage(img); png.Position=0;
                        Clipboard.SetDataObject(data,true,6,45);
                    }
                } else { data.SetText(File.ReadAllText(p.Entry.Path),TextDataFormat.UnicodeText); Clipboard.SetDataObject(data,true,6,45); }
                handled=Native.GetClipboardSequenceNumber();
                attempts=0;
                CaptureClipboard();
                status.Text="已复制到剪贴板";
            } catch(Exception ex){Error(ex);}
        }
        void ClearHistory() {
            string type = allTypes.Checked ? "全部类型" : picturesOnly.Checked ? "仅图片" : "仅文字";
            string range = scope.SelectedIndex == 0 ? "全部日期" : date.Value.ToString("yyyy-MM-dd");
            var current = Filtered().ToList();
            if (matches != null) type = "搜索匹配的文字";
            var typed = MatchingType().ToList();
            if (typed.Count == 0) { status.Text = "该类型没有可清除的记录"; return; }
            using (var dialog = new Form { Text = "清除历史", Font = Font, StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(460, 288), FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false,
                MinimizeBox = false, ShowInTaskbar = false, AutoScaleMode = AutoScaleMode.Dpi }) {
                var heading = new Label { Text = type + "   ·   当前范围：" + range, AutoSize = true, Location = new Point(20,18) };
                var byDate = new RadioButton { Text = "日期范围（含起止日）", Checked = true, AutoSize = true, Location = new Point(20,52) };
                var first = new DateTimePicker { Format = DateTimePickerFormat.Short, Width = 152, Location = new Point(42,84),
                    Value = scope.SelectedIndex == 0 ? typed.Last().Local.Date : date.Value.Date };
                var until = new Label { Text = "至", AutoSize = true, Location = new Point(204,87) };
                var last = new DateTimePicker { Format = DateTimePickerFormat.Short, Width = 152, Location = new Point(238,84),
                    Value = scope.SelectedIndex == 0 ? DateTime.Today : date.Value.Date };
                var byCount = new RadioButton { Text = "当前范围", AutoSize = true, Location = new Point(20,126) };
                var order = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(126,124), Width = 150 };
                order.Items.AddRange(new object[] { "前几条（最新）", "最早几条" });
                order.SelectedIndex = 0;
                var amount = new NumericUpDown { Minimum = 1, Maximum = Math.Max(1,current.Count),
                    Value = Math.Max(1,Math.Min(10,current.Count)), Location = new Point(285,124), Width = 90 };
                var unit = new Label { Text = "条", AutoSize = true, Location = new Point(383,128) };
                var all = new RadioButton { Text = "当前范围内的全部记录", AutoSize = true, Location = new Point(20,165) };
                var summary = new Label { Location = new Point(20,202), Size = new Size(425,27), ForeColor = Color.Firebrick };
                var clear = new Button { Text = "清除…", Location = new Point(248,240), Size = new Size(90,32) };
                var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Location = new Point(350,240), Size = new Size(90,32) };
                dialog.Controls.AddRange(new Control[] { heading, byDate, first, until, last, byCount, order, amount, unit, all, summary, clear, cancel });
                dialog.CancelButton = cancel;
                List<Entry> selected = null;
                string description = "";
                EventHandler update = delegate {
                    first.Enabled = last.Enabled = byDate.Checked;
                    order.Enabled = amount.Enabled = byCount.Checked;
                    if (byDate.Checked) {
                        description = first.Value.ToString("yyyy-MM-dd") + " 至 " + last.Value.ToString("yyyy-MM-dd");
                        selected = typed.Where(e => e.Local.Date >= first.Value.Date && e.Local.Date <= last.Value.Date).ToList();
                    } else if (byCount.Checked) {
                        description = range + (order.SelectedIndex == 0 ? "，最新 " : "，最早 ") + amount.Value + " 条";
                        selected = (order.SelectedIndex == 0 ? current.AsEnumerable() : current.AsEnumerable().Reverse()).Take((int)amount.Value).ToList();
                    } else {
                        description = range + "，全部记录";
                        selected = current;
                    }
                    clear.Enabled = selected.Count > 0;
                    summary.Text = byDate.Checked && first.Value.Date > last.Value.Date ? "开始日期不能晚于结束日期" :
                        "将清除 " + selected.Count + " 条，释放 " + SizeText(selected.Sum(e => e.Bytes));
                };
                byDate.CheckedChanged += update;
                byCount.CheckedChanged += update;
                all.CheckedChanged += update;
                first.ValueChanged += update;
                last.ValueChanged += update;
                amount.ValueChanged += update;
                order.SelectedIndexChanged += update;
                update(null, EventArgs.Empty);
                clear.Click += delegate {
                    string question = type + " · " + description + "\n确认永久清除 " + selected.Count + " 条记录？";
                    if (MessageBox.Show(dialog, question, "确认清除历史", MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes) dialog.DialogResult = DialogResult.OK;
                };
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try {
                    archive.Delete(selected);
                    status.Text = "已清除 " + selected.Count + " 条记录";
                } catch (Exception ex) { Error(ex); }
                RefreshRows();
            }
        }
        void DisplayCurrent(string description, Image image = null) {
            var old = currentImage.Image;
            currentImage.Image = null;
            if (old != null) old.Dispose();
            currentImage.Visible = image != null;
            current.Text = description;
            if (image == null) return;
            double scale = Math.Min(1, Math.Min(90.0 / image.Width, 42.0 / image.Height));
            currentImage.Image = new Bitmap(image, Math.Max(1, (int)(image.Width * scale)),
                Math.Max(1, (int)(image.Height * scale)));
        }
        bool ReadClipboard(IDataObject data, bool save) {
            if (data == null) {
                if (Native.CountClipboardFormats() != 0) throw new ExternalException("剪贴板暂时不可用");
                DisplayCurrent("空");
                return false;
            }
            if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing", false)) {
                DisplayCurrent("受保护的内容，已隐藏");
                return false;
            }
            var files = data.GetData(DataFormats.FileDrop, false) as string[];
            if (files != null && files.Length > 0) {
                DisplayCurrent("文件  ·  " + Path.GetFileName(files[0]) +
                    (files.Length > 1 ? "  等 " + files.Length + " 项" : ""));
                return false;
            }
            var png = data.GetData("PNG", false) as Stream;
            if (png != null || data.GetDataPresent(DataFormats.Bitmap)) {
                if (png != null && png.CanSeek) png.Position = 0;
                using (var img = png != null ? Image.FromStream(png) : (Image)data.GetData(DataFormats.Bitmap)) {
                    if (img == null) throw new ExternalException("暂时无法读取图片");
                    DisplayCurrent("图片  ·  " + img.Width + " × " + img.Height, img);
                    if (save) archive.Save(true, s => img.Save(s, ImageFormat.Png));
                }
                return save;
            }
            var value = data.GetData(DataFormats.UnicodeText) as string;
            if (!string.IsNullOrEmpty(value)) {
                string sample = value.Length > 360 ? value.Substring(0, 360) + "…" : value;
                sample = sample.Replace('\r',' ').Replace('\n',' ').Replace('\t',' ').Trim();
                DisplayCurrent("文字  ·  " + (sample.Length == 0 ? "（空白文字）" : sample));
                if (save) archive.Save(false, s => {
                    byte[] bytes = Encoding.UTF8.GetBytes(value);
                    s.Write(bytes, 0, bytes.Length);
                });
                return save;
            }
            DisplayCurrent(data.GetFormats(false).Length == 0 ? "空" : "其他格式，无法预览");
            return false;
        }
        void CaptureClipboard() {
            retry.Stop();
            uint seq = Native.GetClipboardSequenceNumber();
            try {
                bool added = ReadClipboard(Clipboard.GetDataObject(), seq != handled);
                handled = seq;
                if (added && Visible) RunSearch();
            } catch (ExternalException) {
                DisplayCurrent("暂时无法读取剪贴板");
                if (++attempts < 10) retry.Start();
            } catch (Exception ex) {
                DisplayCurrent("无法读取或保存剪贴板内容");
                Error(ex);
            }
        }
        bool RegisterShortcut(Keys value, int id) {
            uint mods = 0x4000; // MOD_NOREPEAT
            if ((value & Keys.Control) != 0) mods |= 2;
            if ((value & Keys.Alt) != 0) mods |= 1;
            if ((value & Keys.Shift) != 0) mods |= 4;
            return Native.RegisterHotKey(Handle, id, mods, (uint)(value & Keys.KeyCode));
        }
        string ApplyShortcut(Keys value) {
            if (hotkey && value == shortcut) return null;
            int nextId = hotkeyId == 1 ? 2 : 1;
            if (!RegisterShortcut(value, nextId)) return "该组合键已被占用或由系统保留，请换一个。";
            string temp = ShortcutPath + ".tmp";
            try {
                File.WriteAllText(temp, ((int)value).ToString());
                if (File.Exists(ShortcutPath)) File.Replace(temp, ShortcutPath, null);
                else File.Move(temp, ShortcutPath);
            } catch (Exception ex) {
                Native.UnregisterHotKey(Handle, nextId);
                return "无法保存快捷键：" + ex.Message;
            }
            if (hotkey) Native.UnregisterHotKey(Handle, hotkeyId);
            shortcut = value;
            hotkeyId = nextId;
            hotkey = true;
            status.Text = ShortcutBox.Describe(value) + " 查看历史";
            return null;
        }
        void EditShortcut() {
            using (var dialog = new Form { Text = "快捷键设置", Font = Font, StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false,
                ClientSize = new Size(430, 180), AutoScaleMode = AutoScaleMode.Dpi }) {
                var hint = new Label { Text = "按下 Ctrl、Alt 或 Shift 加字母、数字或 F1–F11。", AutoSize = true, Location = new Point(18, 16) };
                var box = new ShortcutBox(shortcut) { Location = new Point(18, 50), Width = 394, TabIndex = 0 };
                var feedback = new Label { Location = new Point(18, 84), Size = new Size(394, 42), ForeColor = Color.Firebrick };
                var save = new Button { Text = "保存", Location = new Point(238, 134), Size = new Size(82, 30), TabIndex = 1 };
                var cancel = new Button { Text = "取消", Location = new Point(330, 134), Size = new Size(82, 30), DialogResult = DialogResult.Cancel, TabIndex = 2 };
                box.TextChanged += delegate { feedback.Text = ""; };
                save.Click += delegate {
                    var error = ApplyShortcut(box.Shortcut);
                    if (error == null) dialog.DialogResult = DialogResult.OK;
                    else { feedback.Text = error; box.Focus(); }
                };
                dialog.Controls.AddRange(new Control[] { hint, box, feedback, save, cancel });
                dialog.AcceptButton = save;
                dialog.CancelButton = cancel;
                dialog.ActiveControl = box;
                dialog.ShowDialog(this);
            }
        }        protected override void OnHandleCreated(EventArgs e){
            base.OnHandleCreated(e); handled=Native.GetClipboardSequenceNumber();
            listener=Native.AddClipboardFormatListener(Handle); hotkey=RegisterShortcut(shortcut,hotkeyId);
            BeginInvoke(new Action(CaptureClipboard));
            status.Text=!listener ? "无法监听剪贴板" : hotkey ? ShortcutBox.Describe(shortcut) + " 查看历史" : "快捷键被占用，可双击托盘图标";
        }
        protected override void OnHandleDestroyed(EventArgs e){
            if(hotkey)Native.UnregisterHotKey(Handle,hotkeyId); if(listener)Native.RemoveClipboardFormatListener(Handle);
            base.OnHandleDestroyed(e);
        }
        protected override void WndProc(ref Message m){
            base.WndProc(ref m);
            if(m.Msg==0x031D){attempts=0;CaptureClipboard();}
            else if(Enabled && ((m.Msg==0x0312 && hotkey && m.WParam.ToInt32()==hotkeyId) || (uint)m.Msg==Program.ShowMessage)) Reveal();
        }
        void Reveal(){search.Clear();scope.SelectedIndex=0;page=0; RefreshRows(); Show(); WindowState=FormWindowState.Normal; Activate(); list.Focus();}
        protected override bool ProcessCmdKey(ref Message msg,Keys key){
            if (key == (Keys.Control | Keys.F)) { search.Focus(); search.SelectAll(); return true; }
            if (key == Keys.Escape) {
                if (search.TextLength > 0) search.Clear();
                else Hide();
                return true;
            }
            return base.ProcessCmdKey(ref msg,key);
        }
        protected override void OnFormClosing(FormClosingEventArgs e){
            if(!exiting && e.CloseReason==CloseReason.UserClosing){e.Cancel=true; Hide();}base.OnFormClosing(e);
        }
        protected override void Dispose(bool disposing){
            if (disposing && currentImage.Image != null) currentImage.Image.Dispose();
            if (disposing && pendingSearch != null) pendingSearch.Cancel();
            if(disposing){tray.Visible=false;tray.Dispose();retry.Dispose();foreach(Preview p in list.Items)p.Dispose();titleFont.Dispose();metaFont.Dispose();}
            base.Dispose(disposing);
        }
    }
    static class Program {
        internal static readonly uint ShowMessage=Native.RegisterWindowMessage("ClipShelf.Show.7f2362f1");
        [STAThread] static void Main(string[] args){
            bool background = args.Contains("--background", StringComparer.OrdinalIgnoreCase);
            bool first;
            using(var mutex=new Mutex(true,@"Local\ClipShelf.7f2362f1",out first)){
                if(!first){if(!background) Native.PostMessage(new IntPtr(0xffff),ShowMessage,IntPtr.Zero,IntPtr.Zero);return;}
                Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
                try {using(var form=new Shelf(Archive.Open(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ClipShelf")))) {
                    if (background) {
                        // Create the hidden window so Windows can deliver clipboard and hotkey messages.
                        var handle = form.Handle;
                        form.FormClosed += delegate { Application.ExitThread(); };
                        Application.Run();
                    } else {
                        Application.Run(form);
                    }
                }}
                catch(Exception ex){MessageBox.Show(ex.Message,"剪贴收藏夹");}
            }
        }
    }
}




