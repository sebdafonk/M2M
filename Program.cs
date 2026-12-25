using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("M2M")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

namespace M2M
{
    static class Program
    {
        [STAThread]
        static int Main(string[] a)
        {
            Thread.CurrentThread.CurrentCulture = Thread.CurrentThread.CurrentUICulture = CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo("en-US");
            // Ligne de commande : --out dossier [--kits dossier] [--bpm n] [--next-to-kit] [--log fichier] dossiers...
            if (a.Contains("--out"))
            {
                var o = new Options(); string logFile = null;
                for (int i = 0; i < a.Length; i++)
                    if (a[i] == "--out") o.Output = Path.GetFullPath(a[++i]);
                    else if (a[i] == "--kits") o.Kits = a[++i];
                    else if (a[i] == "--log") logFile = a[++i];
                    else if (a[i] == "--bpm") o.DefaultBpm = double.Parse(a[++i], CultureInfo.InvariantCulture);
                    else if (a[i] == "--next-to-kit") o.NextToKit = true;
                    else if (a[i] == "--no-swing") o.Swing = false;
                    else o.Inputs.Add(a[i]);
                var sb = new StringBuilder();
                var c = new Converter(o, s => sb.AppendLine(s), (x, y) => { }, CancellationToken.None);
                try { c.Run(); sb.AppendLine(MainForm.Summary(c)); } catch (Exception e) { sb.AppendLine("STOPPED: " + e); c.Failed++; }
                if (logFile != null) File.WriteAllText(logFile, sb.ToString(), Encoding.UTF8);
                return c.Failed > 0 ? 1 : 0;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(a));
            return 0;
        }
    }

    class MainForm : Form
    {
        readonly ListBox list = new ListBox { IntegralHeight = false, SelectionMode = SelectionMode.MultiExtended, HorizontalScrollbar = true, BorderStyle = BorderStyle.None, Dock = DockStyle.Fill };
        readonly Label hint = new Label { Text = "Drop folders containing .mxgrp files here", TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Fill, ForeColor = Color.DimGray };
        readonly TextBox output = new TextBox(), kits = new TextBox();
        readonly NumericUpDown bpm = new NumericUpDown { Minimum = 30, Maximum = 300, Value = 120, Width = 60 };
        readonly CheckBox next = new CheckBox { Text = "Also copy the .mpcpattern files next to the .xpm kits (never replaces an existing file)", AutoSize = true };
        readonly CheckBox swing = new CheckBox { Text = "Apply the kit swing", AutoSize = true, Checked = true };
        readonly Button go = new Button { Text = "Convert", Width = 130, Height = 32 }, open = new Button { Text = "Open folder", Width = 130, Height = 32 };
        readonly Button remove = new Button { Text = "Remove", AutoSize = true }, clear = new Button { Text = "Clear", AutoSize = true };
        readonly ProgressBar bar = new ProgressBar { Dock = DockStyle.Fill, Height = 20 };
        readonly TextBox log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill, BackColor = Color.White, Font = new Font("Consolas", 9) };
        readonly string ini = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "M2M.ini");
        CancellationTokenSource stop;

        public MainForm(string[] args)
        {
            Text = "M2M: Maschine patterns to MPC (.mpcpattern) and MIDI (.mid)";
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (ArgumentException) { }      // chemin réseau : icône par défaut
            Font = new Font("Segoe UI", 9); AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(780, 640); MinimumSize = new Size(620, 520); StartPosition = FormStartPosition.CenterScreen;

            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Padding = new Padding(10) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
            for (int i = 0; i < 6; i++) t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 60));

            var drop = new Panel { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.White };
            drop.Controls.Add(hint); drop.Controls.Add(list); hint.BringToFront();
            t.Controls.Add(drop, 0, 0); t.SetColumnSpan(drop, 3);
            var lb = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) }; lb.Controls.Add(remove); lb.Controls.Add(clear);
            t.Controls.Add(lb, 0, 1); t.SetColumnSpan(lb, 3);
            Row(t, 2, "Output folder", output, "Folder where the .mpcpattern and .mid files are written");
            Row(t, 3, "Match pads (optional)", kits, "Your existing MPC kits (.xpm): read to put the notes on the right pads, never created or changed");
            var opt = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
            opt.Controls.Add(new Label { Text = "BPM if unknown", AutoSize = true, Margin = new Padding(3, 6, 0, 0) }); opt.Controls.Add(bpm); swing.Margin = next.Margin = new Padding(16, 5, 0, 0); opt.Controls.Add(swing); opt.Controls.Add(next);
            t.Controls.Add(opt, 0, 4); t.SetColumnSpan(opt, 2);
            var act = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 6, 0, 6) }; act.Controls.Add(go); act.Controls.Add(open);
            t.Controls.Add(act, 0, 5); t.SetColumnSpan(act, 2);
            var logo = new PictureBox { Image = Image.FromStream(typeof(MainForm).Assembly.GetManifestResourceStream("logo.png")), Size = new Size(56, 56), SizeMode = PictureBoxSizeMode.CenterImage, Anchor = AnchorStyles.Right, AccessibleName = "DAFONK" };
            t.Controls.Add(logo, 2, 4); t.SetRowSpan(logo, 2);
            t.Controls.Add(bar, 0, 6); t.SetColumnSpan(bar, 3);
            t.Controls.Add(log, 0, 7); t.SetColumnSpan(log, 3);
            Controls.Add(t);

            foreach (Control c in new Control[] { this, drop, list, hint })
            {
                c.AllowDrop = true;
                c.DragEnter += (s, e) => e.Effect = stop == null && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                c.DragDrop += (s, e) => { if (stop == null) AddPaths((string[])e.Data.GetData(DataFormats.FileDrop)); };
            }
            remove.Click += (s, e) => { foreach (var x in list.SelectedItems.Cast<object>().ToList()) list.Items.Remove(x); Refresh_(); };
            clear.Click += (s, e) => { list.Items.Clear(); Refresh_(); };
            go.Click += (s, e) => { if (stop != null) { stop.Cancel(); go.Enabled = false; } else Start(); };
            open.Click += (s, e) => { if (Directory.Exists(output.Text)) Process.Start("explorer.exe", "\"" + output.Text + "\""); };
            FormClosing += (s, e) => { if (stop != null) stop.Cancel(); Save(); };
            LoadIni(); AddPaths(args);
        }

        void Row(TableLayoutPanel t, int row, string text, TextBox box, string title)
        {
            box.Dock = DockStyle.Fill; box.AllowDrop = true;
            box.DragEnter += (s, e) => e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            box.DragDrop += (s, e) => { var p = ((string[])e.Data.GetData(DataFormats.FileDrop))[0]; if (Directory.Exists(p)) box.Text = p; };
            var b = new Button { Text = "Browse...", AutoSize = true };
            b.Click += (s, e) => { using (var f = new FolderBrowserDialog { Description = title, SelectedPath = box.Text }) if (f.ShowDialog(this) == DialogResult.OK) box.Text = f.SelectedPath; };
            t.Controls.Add(new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row); t.Controls.Add(box, 1, row); t.Controls.Add(b, 2, row);
        }

        void AddPaths(IEnumerable<string> p)
        {
            foreach (var x in p)
                if ((Directory.Exists(x) || x.EndsWith(".mxgrp", StringComparison.OrdinalIgnoreCase)) && !list.Items.Contains(x)) list.Items.Add(x);
            Refresh_();
        }
        void Refresh_() { hint.Visible = list.Items.Count == 0; }

        void LoadIni()
        {
            if (!File.Exists(ini)) return;
            foreach (var l in File.ReadAllLines(ini))
            {
                int i = l.IndexOf('='); if (i < 0) continue; string k = l.Substring(0, i), v = l.Substring(i + 1); decimal n;
                if (k == "sortie") output.Text = v; else if (k == "kits") kits.Text = v; else if (k == "copie") next.Checked = v == "1"; else if (k == "swing") swing.Checked = v == "1";
                else if (k == "bpm" && decimal.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out n) && n >= 30 && n <= 300) bpm.Value = n;
            }
        }
        void Save()
        {
            try { File.WriteAllLines(ini, new[] { "sortie=" + output.Text, "kits=" + kits.Text, "bpm=" + bpm.Value.ToString(CultureInfo.InvariantCulture), "copie=" + (next.Checked ? "1" : "0"), "swing=" + (swing.Checked ? "1" : "0") }); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        public static string Summary(Converter c)
        {
            return Environment.NewLine + "Done: " + c.Files_ + " patterns written (.mpcpattern + .mid)" + (c.Instruments > 0 ? ", plus " + c.Instruments + " instrument .mpcpattern files" : "") + ", " + c.Groups + " groups read, " + c.NoPattern + " without patterns, " + c.Failed + " failed, "
                + c.Unmatched + " without .xpm kit, " + c.NoTempo + " with unknown tempo" + (c.Kept > 0 ? ", " + c.Kept + " .mpcpattern files already next to the kits and kept" : "") + "."
                + (c.IndexTodo > 0 ? Environment.NewLine + "WARNING: " + c.IndexTodo + " expansion(s) with an outdated index. Close MPC and convert again, otherwise the patterns will not show up there." : "");
        }

        void Start()
        {
            if (list.Items.Count == 0) { MessageBox.Show(this, "Drop a Maschine folder into the list first.", Text); return; }
            string dir = output.Text.Trim();
            if (dir == "" || !Path.IsPathRooted(dir)) { MessageBox.Show(this, "Choose the output folder.", Text); return; }
            try { Directory.CreateDirectory(dir); } catch (Exception e) { MessageBox.Show(this, "Output folder cannot be used: " + e.Message, Text); return; }
            var o = new Options { Inputs = list.Items.Cast<string>().ToList(), Output = dir, Kits = kits.Text.Trim(), DefaultBpm = (double)bpm.Value, NextToKit = next.Checked, Swing = swing.Checked };
            Save(); log.Clear(); bar.Value = 0; stop = new CancellationTokenSource(); go.Text = "Stop"; remove.Enabled = clear.Enabled = false;
            var c = new Converter(o, s => Ui(() => log.AppendText(s + Environment.NewLine)), (x, y) => Ui(() => { bar.Maximum = y; bar.Value = x; }), stop.Token);
            Task.Factory.StartNew(() =>
            {
                string end; try { c.Run(); end = Summary(c); } catch (Exception e) { end = "STOPPED: " + e.Message; }
                Ui(() => { log.AppendText(end + Environment.NewLine); stop = null; go.Text = "Convert"; go.Enabled = remove.Enabled = clear.Enabled = true; });
            }, TaskCreationOptions.LongRunning);
        }
        void Ui(Action a) { try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch (InvalidOperationException) { } }
    }
}
