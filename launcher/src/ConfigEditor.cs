// Generic editor for Solar Engine's config.json. The layout comes from the file itself plus the
// schema read from Configuration.kt: every module becomes a group, booleans become checkboxes,
// strings/numbers text boxes, string lists an editable list. Unknown keys are shown and kept.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace SolarLauncher
{
    public sealed class ListEditor : UserControl
    {
        readonly ListBox list = new ListBox();
        readonly ComboBox input = new ComboBox();

        public ListEditor(IEnumerable<string> items, IEnumerable<string> suggestions)
        {
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            list.Width = 260; list.Height = 130; list.IntegralHeight = false;
            foreach (string i in items) list.Items.Add(i);
            input.Width = 260; input.DropDownStyle = ComboBoxStyle.DropDown;
            input.Items.AddRange(suggestions.Cast<object>().ToArray());
            input.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { AddItem(); e.SuppressKeyPress = true; } };

            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.FlowDirection = FlowDirection.TopDown; buttons.AutoSize = true; buttons.WrapContents = false;
            buttons.Controls.Add(Btn("Add", (s, e) => AddItem()));
            buttons.Controls.Add(Btn("Remove", (s, e) => { int i = list.SelectedIndex; if (i >= 0) { list.Items.RemoveAt(i); if (list.Items.Count > 0) list.SelectedIndex = Math.Min(i, list.Items.Count - 1); } }));
            buttons.Controls.Add(Btn("Up", (s, e) => MoveItem(-1)));
            buttons.Controls.Add(Btn("Down", (s, e) => MoveItem(1)));

            TableLayoutPanel t = new TableLayoutPanel();
            t.AutoSize = true; t.ColumnCount = 2; t.RowCount = 2;
            t.Controls.Add(list, 0, 0); t.Controls.Add(buttons, 1, 0); t.SetRowSpan(buttons, 2);
            t.Controls.Add(input, 0, 1);
            Controls.Add(t);
        }

        static Button Btn(string text, EventHandler h) { Button b = new Button(); b.Text = text; b.Width = 75; b.Click += h; return b; }

        void AddItem()
        {
            string v = input.Text.Trim();
            if (v.Length == 0) return;
            if (!list.Items.Contains(v)) list.Items.Add(v);
            input.Text = "";
        }

        void MoveItem(int d)
        {
            int i = list.SelectedIndex, j = i + d;
            if (i < 0 || j < 0 || j >= list.Items.Count) return;
            object o = list.Items[i]; list.Items.RemoveAt(i); list.Items.Insert(j, o); list.SelectedIndex = j;
        }

        public List<string> Values { get { return list.Items.Cast<object>().Select(o => o.ToString()).ToList(); } }
    }

    public sealed class ConfigEditor : UserControl
    {
        readonly Func<LauncherSettings> settings;
        readonly Action<string> log;
        readonly Panel scroll = new Panel();
        readonly Label header = new Label();
        readonly List<Func<string>> savers = new List<Func<string>>();   // each returns an error or null
        readonly ToolTip tips = new ToolTip();
        JObj root;
        string indent = "  ", trailing = "\n", loadedDisk = "", baseline = "";
        ConfigSchema schema;
        int added;

        public ConfigEditor(Func<LauncherSettings> settings, Action<string> log)
        {
            this.settings = settings;
            this.log = log;
            Dock = DockStyle.Fill;

            FlowLayoutPanel top = new FlowLayoutPanel();
            top.Dock = DockStyle.Top; top.Height = 36; top.Padding = new Padding(4);
            Button save = new Button(); save.Text = "Save config.json"; save.Width = 130; save.Click += (s, e) => Save();
            Button reload = new Button(); reload.Text = "Reload"; reload.Width = 80; reload.Click += (s, e) => LoadConfig();
            Button open = new Button(); open.Text = "Open folder"; open.Width = 90;
            open.Click += (s, e) => { try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + settings().ActiveConfigPath + "\""); } catch { } };
            top.Controls.Add(save); top.Controls.Add(reload); top.Controls.Add(open);
            header.AutoSize = true; header.Padding = new Padding(8, 8, 0, 0);
            top.Controls.Add(header);

            scroll.Dock = DockStyle.Fill; scroll.AutoScroll = true;
            Controls.Add(scroll);
            Controls.Add(top);
        }

        public void LoadConfig()
        {
            LauncherSettings s = settings();
            scroll.Controls.Clear();
            savers.Clear();
            schema = null;
            try { if (File.Exists(s.ActiveSchemaPath)) schema = ConfigSchema.Load(s.ActiveSchemaPath); }
            catch (Exception e) { log("Could not read the config schema (" + e.Message + "); showing config.json as-is."); }
            try
            {
                string text = File.Exists(s.ActiveConfigPath) ? Util.ReadText(s.ActiveConfigPath) : "";
                loadedDisk = text;
                if (text.Trim().Length == 0) text = "{}";
                indent = Json.DetectIndent(text);
                trailing = text.EndsWith("\r\n") ? "\r\n" : text.EndsWith("\n") ? "\n" : "";
                root = (JObj)Json.Parse(text);
            }
            catch (Exception e)
            {
                header.Text = "config.json could not be parsed: " + e.Message;
                root = null;
                return;
            }
            added = schema == null ? 0 : ConfigSchema.AddMissing(root, schema.Root);
            baseline = Json.Write(root, indent) + trailing;
            header.Text = s.ActiveConfigPath + (schema == null ? "   (no schema: descriptions unavailable)" : "") +
                          (added > 0 ? "   " + added + " missing key(s) filled with defaults; Save to write them" : "");

            FlowLayoutPanel body = Column();
            body.Padding = new Padding(6);
            JObj modules = root.Obj("modules");
            SchemaNode modSchema = schema == null ? null : schema.Root.Child("modules");
            if (modules != null)
            {
                foreach (KeyValuePair<string, object> kv in modules.ToList())
                {
                    SchemaNode ns = modSchema == null ? null : modSchema.Child(kv.Key);
                    body.Controls.Add(Field(modules, kv.Key, ns, true));
                }
            }
            // Other top-level keys (e.g. "debug") in a "General" group.
            List<KeyValuePair<string, object>> others = root.Where(kv => kv.Key != "modules").ToList();
            if (others.Count > 0)
            {
                GroupBox g = Group("General");
                FlowLayoutPanel inner = (FlowLayoutPanel)g.Controls[0];
                foreach (KeyValuePair<string, object> kv in others)
                    inner.Controls.Add(Field(root, kv.Key, schema == null ? null : schema.Root.Child(kv.Key), false));
                body.Controls.Add(g);
            }
            scroll.Controls.Add(body);
        }

        static FlowLayoutPanel Column()
        {
            FlowLayoutPanel f = new FlowLayoutPanel();
            f.FlowDirection = FlowDirection.TopDown; f.WrapContents = false; f.AutoSize = true; f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            return f;
        }

        static GroupBox Group(string title)
        {
            GroupBox g = new GroupBox();
            g.Text = title; g.AutoSize = true; g.AutoSizeMode = AutoSizeMode.GrowAndShrink; g.MinimumSize = new Size(760, 0);
            g.Padding = new Padding(8, 4, 8, 6); g.Margin = new Padding(3, 3, 3, 8);
            FlowLayoutPanel inner = Column(); inner.Dock = DockStyle.Fill;
            g.Controls.Add(inner);
            return g;
        }

        static Label Desc(string text)
        {
            Label l = new Label();
            l.Text = text; l.AutoSize = true; l.MaximumSize = new Size(720, 0); l.ForeColor = SystemColors.GrayText;
            l.Margin = new Padding(20, 0, 3, 6);
            return l;
        }

        static string Pretty(string key)
        {
            if (key == "isEnabled") return "Enabled";
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < key.Length; i++)
            {
                char c = key[i];
                if (i == 0) sb.Append(char.ToUpperInvariant(c));
                else if (char.IsUpper(c) && !char.IsUpper(key[i - 1])) { sb.Append(' '); sb.Append(c); }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        Control Field(JObj owner, string key, SchemaNode ns, bool asModule)
        {
            object v = owner.Get(key);
            string desc = ns == null ? null : ns.Description;
            if (v is JObj)
            {
                GroupBox g = Group(asModule ? key : Pretty(key) + "  (" + key + ")");
                FlowLayoutPanel inner = (FlowLayoutPanel)g.Controls[0];
                if (!string.IsNullOrEmpty(desc)) inner.Controls.Add(Desc(desc));
                if (ns == null && asModule) inner.Controls.Add(Desc("Not in this build's schema (unknown to Configuration.kt); kept as-is."));
                JObj child = (JObj)v;
                foreach (KeyValuePair<string, object> kv in child.ToList())
                    inner.Controls.Add(Field(child, kv.Key, ns == null ? null : ns.Child(kv.Key), false));
                return g;
            }

            FlowLayoutPanel row = Column();
            row.Margin = new Padding(3, 2, 3, 2);
            if (v is bool)
            {
                CheckBox cb = new CheckBox();
                cb.Text = Pretty(key) + "   (" + key + ")"; cb.AutoSize = true; cb.Checked = (bool)v;
                if (key == "isEnabled") cb.Font = new Font(cb.Font, FontStyle.Bold);
                row.Controls.Add(cb);
                savers.Add(() => { owner.Set(key, cb.Checked); return null; });
            }
            else if (v is string || v is JNum || (v == null && ns != null && (ns.Kind == SchemaKind.String || ns.Kind == SchemaKind.Number)))
            {
                Label l = new Label(); l.Text = Pretty(key) + "   (" + key + ")"; l.AutoSize = true;
                TextBox tb = new TextBox(); tb.Width = 420; tb.Text = v == null ? "" : v.ToString();
                row.Controls.Add(l); row.Controls.Add(tb);
                bool number = v is JNum || (ns != null && ns.Kind == SchemaKind.Number);
                savers.Add(() =>
                {
                    if (number)
                    {
                        double d;
                        if (!double.TryParse(tb.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return key + " must be a number";
                        owner.Set(key, new JNum(tb.Text.Trim()));
                    }
                    else owner.Set(key, tb.Text);
                    return null;
                });
            }
            else if (v is JArr && ((JArr)v).All(x => x is string))
            {
                Label l = new Label(); l.Text = Pretty(key) + "   (" + key + ")"; l.AutoSize = true;
                ListEditor le = new ListEditor(((JArr)v).Cast<string>(), ns == null ? new List<string>() : ns.Suggestions);
                row.Controls.Add(l); row.Controls.Add(le);
                savers.Add(() => { JArr a = new JArr(); foreach (string x in le.Values) a.Add(x); owner.Set(key, a); return null; });
            }
            else
            {
                Label l = new Label(); l.Text = Pretty(key) + "   (" + key + ", raw JSON)"; l.AutoSize = true;
                TextBox tb = new TextBox(); tb.Width = 600; tb.Text = Json.Compact(v);
                row.Controls.Add(l); row.Controls.Add(tb);
                savers.Add(() =>
                {
                    try { owner.Set(key, Json.Parse(tb.Text)); return null; }
                    catch (Exception e) { return key + ": invalid JSON (" + e.Message + ")"; }
                });
            }
            if (!string.IsNullOrEmpty(desc)) { row.Controls.Add(Desc(desc)); tips.SetToolTip(row.Controls[0], desc); }
            return row;
        }

        /// <summary>Saves only if the user changed something in the GUI (used right before launching).</summary>
        public bool SaveIfChanged() { return Save(false); }

        public bool Save() { return Save(true); }

        bool Save(bool always)
        {
            if (root == null) { if (always) MessageBox.Show(this, "Nothing loaded.", "Solar Launcher"); return !always; }
            List<string> errors = savers.Select(f => f()).Where(e => e != null).ToList();
            if (errors.Count > 0) { MessageBox.Show(this, string.Join("\n", errors), "Not saved", MessageBoxButtons.OK, MessageBoxIcon.Warning); return false; }
            string path = settings().ActiveConfigPath;
            string newText = Json.Write(root, indent) + trailing;
            if (!always && newText == baseline) return true;
            try
            {
                string disk = File.Exists(path) ? Util.ReadText(path) : "";
                if (disk != loadedDisk)
                {
                    DialogResult d = MessageBox.Show(this, "config.json was changed by another program after it was loaded here.\n\n" +
                        "Yes = overwrite it with what is shown here\nNo = discard my edits and reload it\nCancel = do nothing",
                        "config.json changed", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
                    if (d == DialogResult.No) { LoadConfig(); return true; }
                    if (d != DialogResult.Yes) return false;
                }
                if (File.Exists(path)) File.Copy(path, path + ".bak", true);
                Util.WriteTextAtomic(path, newText);
                loadedDisk = newText;
                baseline = newText;
                log("Saved " + path + " (previous version in config.json.bak).");
                header.Text = path + "   saved " + DateTime.Now.ToString("HH:mm:ss");
                return true;
            }
            catch (Exception e)
            {
                MessageBox.Show(this, "Could not save: " + e.Message, "Solar Launcher", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }
    }
}
