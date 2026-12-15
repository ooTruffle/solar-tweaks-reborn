// Reads the Solar Engine config schema straight from Configuration.kt at runtime:
// data classes, property types, defaults and the KDoc comment above each property.
// Nothing is hard-coded, so new keys added to the engine show up in the GUI automatically.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace SolarLauncher
{
    public enum SchemaKind { Bool, String, Number, StringList, Object, Unknown }

    public sealed class SchemaNode
    {
        public string Name;
        public string TypeName;
        public SchemaKind Kind;
        public string Description = "";
        public object Default;                    // JSON value (bool/string/JNum/JArr/JObj)
        public List<SchemaNode> Children = new List<SchemaNode>();
        public List<string> Suggestions = new List<string>();

        public SchemaNode Child(string name)
        {
            foreach (SchemaNode c in Children) if (c.Name == name) return c;
            return null;
        }
    }

    public sealed class ConfigSchema
    {
        sealed class KProp { public string Name, Type, DefaultExpr, Doc; }
        sealed class KClass { public string Name; public List<KProp> Props = new List<KProp>(); }

        readonly Dictionary<string, KClass> classes = new Dictionary<string, KClass>();
        public SchemaNode Root;
        public string SourcePath;

        public static ConfigSchema Load(string path)
        {
            ConfigSchema s = new ConfigSchema();
            s.SourcePath = path;
            s.ParseClasses(File.ReadAllText(path));
            if (!s.classes.ContainsKey("Configuration")) throw new InvalidDataException("No 'data class Configuration' in " + path);
            s.Root = s.BuildClass("Configuration", "Configuration", null, 0);
            return s;
        }

        // ---------------------------------------------------------------- parsing
        void ParseClasses(string src)
        {
            Regex head = new Regex(@"data\s+class\s+(\w+)\s*\(");
            foreach (Match m in head.Matches(src))
            {
                int open = m.Index + m.Length - 1;
                int close = MatchParen(src, open);
                if (close < 0) continue;
                KClass k = new KClass();
                k.Name = m.Groups[1].Value;
                ParseProps(src.Substring(open + 1, close - open - 1), k);
                classes[k.Name] = k;
            }
        }

        static int MatchParen(string s, int open)
        {
            int depth = 0;
            for (int i = open; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '"') { i = SkipString(s, i); continue; }
                if (c == '/' && i + 1 < s.Length && s[i + 1] == '*') { int e = s.IndexOf("*/", i + 2); if (e < 0) return -1; i = e + 1; continue; }
                if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { int e = s.IndexOf('\n', i); if (e < 0) return -1; i = e; continue; }
                if (c == '(' || c == '[' || c == '{') depth++;
                else if (c == ')' || c == ']' || c == '}') { depth--; if (depth == 0) return i; }
            }
            return -1;
        }

        static int SkipString(string s, int i)
        {
            for (int j = i + 1; j < s.Length; j++)
            {
                if (s[j] == '\\') { j++; continue; }
                if (s[j] == '"') return j;
            }
            return s.Length - 1;
        }

        static void ParseProps(string body, KClass k)
        {
            int i = 0;
            string pendingDoc = null;
            while (i < body.Length)
            {
                char c = body[i];
                if (char.IsWhiteSpace(c) || c == ',') { i++; continue; }
                if (c == '/' && i + 2 < body.Length && body[i + 1] == '*')
                {
                    int e = body.IndexOf("*/", i + 2);
                    if (e < 0) break;
                    pendingDoc = CleanDoc(body.Substring(i + 2, e - i - 2));
                    i = e + 2;
                    continue;
                }
                if (c == '/' && i + 1 < body.Length && body[i + 1] == '/')
                {
                    int e = body.IndexOf('\n', i);
                    i = e < 0 ? body.Length : e + 1;
                    continue;
                }
                if (c == '@') { while (i < body.Length && !char.IsWhiteSpace(body[i])) i++; continue; }
                // One "val name: Type = default" entry, up to the next top-level comma.
                int end = TopLevelComma(body, i);
                string decl = body.Substring(i, end - i).Trim();
                i = end + 1;
                Match m = Regex.Match(decl, @"^(?:(?:private|override|public|internal)\s+)*va[lr]\s+(\w+)\s*:\s*([^=]+?)\s*(?:=\s*([\s\S]+))?$");
                if (!m.Success) { pendingDoc = null; continue; }
                KProp p = new KProp();
                p.Name = m.Groups[1].Value;
                p.Type = m.Groups[2].Value.Trim();
                p.DefaultExpr = m.Groups[3].Success ? m.Groups[3].Value.Trim() : null;
                p.Doc = pendingDoc ?? "";
                pendingDoc = null;
                k.Props.Add(p);
            }
        }

        static int TopLevelComma(string s, int start)
        {
            int depth = 0;
            for (int i = start; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '"') { i = SkipString(s, i); continue; }
                if (c == '/' && i + 1 < s.Length && s[i + 1] == '*') { int e = s.IndexOf("*/", i + 2); if (e < 0) return s.Length; i = e + 1; continue; }
                if (c == '(' || c == '[' || c == '{' || c == '<') depth++;
                else if (c == ')' || c == ']' || c == '}' || c == '>') depth--;
                else if (c == ',' && depth == 0) return i;
            }
            return s.Length;
        }

        static string CleanDoc(string raw)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string line in raw.Split('\n'))
            {
                string t = line.Trim();
                if (t.StartsWith("*")) t = t.Substring(1).Trim();
                if (t.Length == 0) continue;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(t);
            }
            return sb.ToString();
        }

        // ---------------------------------------------------------------- tree building
        SchemaNode BuildClass(string name, string className, List<string> ctorArgs, int depth)
        {
            SchemaNode node = new SchemaNode();
            node.Name = name;
            node.TypeName = className;
            node.Kind = SchemaKind.Object;
            KClass k;
            if (depth > 8 || !classes.TryGetValue(className, out k)) { node.Kind = SchemaKind.Unknown; return node; }

            // Constructor overrides such as Toggle(true) or WindowTitle(title = "x").
            Dictionary<string, string> overrides = new Dictionary<string, string>();
            if (ctorArgs != null)
            {
                for (int a = 0; a < ctorArgs.Count; a++)
                {
                    Match named = Regex.Match(ctorArgs[a], @"^(\w+)\s*=\s*([\s\S]+)$");
                    if (named.Success && !ctorArgs[a].TrimStart().StartsWith("\"")) overrides[named.Groups[1].Value] = named.Groups[2].Value.Trim();
                    else if (a < k.Props.Count) overrides[k.Props[a].Name] = ctorArgs[a];
                }
            }

            JObj def = new JObj();
            foreach (KProp p in k.Props)
            {
                string expr = overrides.ContainsKey(p.Name) ? overrides[p.Name] : p.DefaultExpr;
                SchemaNode c = BuildProp(p, expr, depth);
                node.Children.Add(c);
                def.Set(p.Name, c.Default);
            }
            node.Default = def;
            return node;
        }

        SchemaNode BuildProp(KProp p, string expr, int depth)
        {
            string type = p.Type.Replace("?", "").Trim();
            SchemaNode n;
            if (classes.ContainsKey(type))
            {
                List<string> args = null;
                if (expr != null)
                {
                    Match call = Regex.Match(expr, @"^" + Regex.Escape(type) + @"\s*\(([\s\S]*)\)$");
                    if (call.Success) args = SplitArgs(call.Groups[1].Value);
                }
                n = BuildClass(p.Name, type, args, depth + 1);
            }
            else
            {
                n = new SchemaNode();
                n.Name = p.Name;
                n.TypeName = type;
                if (type == "Boolean") { n.Kind = SchemaKind.Bool; n.Default = expr != null && expr.Trim() == "true"; }
                else if (type == "String") { n.Kind = SchemaKind.String; n.Default = expr != null ? StringLiteral(expr) : ""; }
                else if (type == "Int" || type == "Long" || type == "Float" || type == "Double")
                {
                    n.Kind = SchemaKind.Number;
                    string num = expr == null ? "0" : Regex.Replace(expr.Trim(), "[LlFfDd]$", "");
                    n.Default = new JNum(num);
                }
                else if (Regex.IsMatch(type, @"^(List|Set|Collection)<\s*String\s*>$"))
                {
                    n.Kind = SchemaKind.StringList;
                    JArr arr = new JArr();
                    if (expr != null)
                    {
                        Match lm = Regex.Match(expr, @"^(?:listOf|setOf|mutableListOf|arrayListOf)\s*\(([\s\S]*)\)$");
                        if (lm.Success) foreach (string a in SplitArgs(lm.Groups[1].Value)) if (a.Length > 0) arr.Add(StringLiteral(a));
                    }
                    n.Default = arr;
                }
                else { n.Kind = SchemaKind.Unknown; n.Default = null; }
            }
            n.Description = p.Doc;
            if (n.Kind == SchemaKind.StringList) n.Suggestions = ExtractSuggestions(p.Doc, n.Default as JArr);
            return n;
        }

        static List<string> SplitArgs(string s)
        {
            List<string> r = new List<string>();
            int i = 0;
            while (i <= s.Length)
            {
                int e = TopLevelComma(s, i);
                string a = s.Substring(i, e - i).Trim();
                if (a.Length > 0) r.Add(a);
                i = e + 1;
                if (e >= s.Length) break;
            }
            return r;
        }

        static string StringLiteral(string expr)
        {
            string t = expr.Trim();
            if (t.StartsWith("\"") && t.EndsWith("\"") && t.Length >= 2)
                return t.Substring(1, t.Length - 2).Replace("\\\"", "\"").Replace("\\\\", "\\");
            return t;
        }

        /// <summary>Identifier lists in a comment such as "Icon buttons: btnMenu, btnLocker." become suggestions.</summary>
        static List<string> ExtractSuggestions(string doc, JArr defaults)
        {
            List<string> r = new List<string>();
            foreach (Match m in Regex.Matches(doc ?? "", @":\s*((?:[A-Za-z]\w*(?:\s*\([^)]*\))?\s*,\s*)+[A-Za-z]\w*)"))
            {
                foreach (string part in m.Groups[1].Value.Split(','))
                {
                    string id = Regex.Replace(part, @"\([^)]*\)", "").Trim();
                    if (Regex.IsMatch(id, @"^[A-Za-z]\w*$") && !r.Contains(id)) r.Add(id);
                }
            }
            if (defaults != null) foreach (object o in defaults) { string s = o as string; if (s != null && !r.Contains(s)) r.Add(s); }
            return r;
        }

        // ---------------------------------------------------------------- merging
        /// <summary>Adds keys that exist in the schema but are missing from the config. Never removes or changes existing keys.</summary>
        public static int AddMissing(JObj target, SchemaNode node)
        {
            int added = 0;
            if (node == null || node.Kind != SchemaKind.Object) return 0;
            foreach (SchemaNode c in node.Children)
            {
                if (!target.Has(c.Name))
                {
                    target.Set(c.Name, DeepCopy(c.Default));
                    added++;
                }
                else if (c.Kind == SchemaKind.Object)
                {
                    JObj sub = target.Obj(c.Name);
                    if (sub != null) added += AddMissing(sub, c);
                }
            }
            return added;
        }

        public static object DeepCopy(object v)
        {
            JObj o = v as JObj;
            if (o != null) { JObj r = new JObj(); foreach (KeyValuePair<string, object> kv in o) r.Set(kv.Key, DeepCopy(kv.Value)); return r; }
            JArr a = v as JArr;
            if (a != null) { JArr r = new JArr(); foreach (object x in a) r.Add(DeepCopy(x)); return r; }
            return v;
        }
    }
}
