// Minimal ordered JSON reader/writer (C# 5, no dependencies).
// Keeps key order, keeps numbers exactly as written and never drops unknown keys,
// so config.json / accounts.json round-trip without losing anything.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SolarLauncher
{
    public sealed class JNum
    {
        public readonly string Raw;
        public JNum(string raw) { Raw = raw; }
        public override string ToString() { return Raw; }
        public double AsDouble() { return double.Parse(Raw, CultureInfo.InvariantCulture); }
    }

    public sealed class JObj : List<KeyValuePair<string, object>>
    {
        public bool Has(string key) { return IndexOf(key) >= 0; }

        public int IndexOf(string key)
        {
            for (int i = 0; i < Count; i++) if (this[i].Key == key) return i;
            return -1;
        }

        public object Get(string key)
        {
            int i = IndexOf(key);
            return i < 0 ? null : this[i].Value;
        }

        public void Set(string key, object value)
        {
            int i = IndexOf(key);
            if (i < 0) Add(new KeyValuePair<string, object>(key, value));
            else this[i] = new KeyValuePair<string, object>(key, value);
        }

        public bool Remove(string key)
        {
            int i = IndexOf(key);
            if (i < 0) return false;
            RemoveAt(i);
            return true;
        }

        public JObj Obj(string key) { return Get(key) as JObj; }
        public JArr Arr(string key) { return Get(key) as JArr; }

        public string Str(string key)
        {
            object v = Get(key);
            if (v == null) return null;
            if (v is string) return (string)v;
            return v.ToString();
        }

        public bool Bool(string key, bool def)
        {
            object v = Get(key);
            return v is bool ? (bool)v : def;
        }

        public int Int(string key, int def)
        {
            object v = Get(key);
            JNum n = v as JNum;
            if (n != null)
            {
                double d;
                if (double.TryParse(n.Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return (int)d;
            }
            string s = v as string;
            int r;
            if (s != null && int.TryParse(s, out r)) return r;
            return def;
        }
    }

    public sealed class JArr : List<object> { }

    public static class Json
    {
        public static object Parse(string text)
        {
            int p = 0;
            // Skip UTF-8 BOM if present.
            if (text.Length > 0 && text[0] == '﻿') p = 1;
            object v = ParseValue(text, ref p);
            SkipWs(text, ref p);
            if (p != text.Length) throw new FormatException("Unexpected data after JSON value at " + p);
            return v;
        }

        static void SkipWs(string s, ref int p)
        {
            while (p < s.Length && (s[p] == ' ' || s[p] == '\t' || s[p] == '\r' || s[p] == '\n')) p++;
        }

        static object ParseValue(string s, ref int p)
        {
            SkipWs(s, ref p);
            if (p >= s.Length) throw new FormatException("Unexpected end of JSON");
            char c = s[p];
            if (c == '{') return ParseObject(s, ref p);
            if (c == '[') return ParseArray(s, ref p);
            if (c == '"') return ParseString(s, ref p);
            if (c == 't' && string.CompareOrdinal(s, p, "true", 0, 4) == 0) { p += 4; return true; }
            if (c == 'f' && string.CompareOrdinal(s, p, "false", 0, 5) == 0) { p += 5; return false; }
            if (c == 'n' && string.CompareOrdinal(s, p, "null", 0, 4) == 0) { p += 4; return null; }
            if (c == '-' || (c >= '0' && c <= '9'))
            {
                int start = p;
                p++;
                while (p < s.Length && "0123456789.eE+-".IndexOf(s[p]) >= 0) p++;
                return new JNum(s.Substring(start, p - start));
            }
            throw new FormatException("Unexpected character '" + c + "' at " + p);
        }

        static JObj ParseObject(string s, ref int p)
        {
            JObj o = new JObj();
            p++;
            SkipWs(s, ref p);
            if (p < s.Length && s[p] == '}') { p++; return o; }
            while (true)
            {
                SkipWs(s, ref p);
                if (p >= s.Length || s[p] != '"') throw new FormatException("Expected key at " + p);
                string k = ParseString(s, ref p);
                SkipWs(s, ref p);
                if (p >= s.Length || s[p] != ':') throw new FormatException("Expected ':' at " + p);
                p++;
                object v = ParseValue(s, ref p);
                o.Set(k, v);
                SkipWs(s, ref p);
                if (p < s.Length && s[p] == ',') { p++; continue; }
                if (p < s.Length && s[p] == '}') { p++; return o; }
                throw new FormatException("Expected ',' or '}' at " + p);
            }
        }

        static JArr ParseArray(string s, ref int p)
        {
            JArr a = new JArr();
            p++;
            SkipWs(s, ref p);
            if (p < s.Length && s[p] == ']') { p++; return a; }
            while (true)
            {
                a.Add(ParseValue(s, ref p));
                SkipWs(s, ref p);
                if (p < s.Length && s[p] == ',') { p++; continue; }
                if (p < s.Length && s[p] == ']') { p++; return a; }
                throw new FormatException("Expected ',' or ']' at " + p);
            }
        }

        static string ParseString(string s, ref int p)
        {
            StringBuilder sb = new StringBuilder();
            p++;
            while (p < s.Length)
            {
                char c = s[p++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (p >= s.Length) break;
                char e = s[p++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        sb.Append((char)Convert.ToInt32(s.Substring(p, 4), 16));
                        p += 4;
                        break;
                    default: throw new FormatException("Bad escape at " + p);
                }
            }
            throw new FormatException("Unterminated string");
        }

        /// <summary>Serializes like JSON.stringify(v, null, indent) / kotlinx prettyPrint.</summary>
        public static string Write(object v, string indent)
        {
            StringBuilder sb = new StringBuilder();
            WriteValue(sb, v, indent, "");
            return sb.ToString();
        }

        /// <summary>Compact single-line form (for request bodies and command-line args).</summary>
        public static string Compact(object v)
        {
            StringBuilder sb = new StringBuilder();
            WriteValue(sb, v, null, "");
            return sb.ToString();
        }

        static void WriteValue(StringBuilder sb, object v, string indent, string cur)
        {
            if (v == null) { sb.Append("null"); return; }
            if (v is bool) { sb.Append((bool)v ? "true" : "false"); return; }
            if (v is JNum) { sb.Append(((JNum)v).Raw); return; }
            if (v is int || v is long) { sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture)); return; }
            if (v is double) { sb.Append(((double)v).ToString("R", CultureInfo.InvariantCulture)); return; }
            if (v is string) { WriteString(sb, (string)v); return; }
            JObj o = v as JObj;
            if (o != null)
            {
                if (o.Count == 0) { sb.Append("{}"); return; }
                sb.Append('{');
                string next = indent == null ? "" : cur + indent;
                for (int i = 0; i < o.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    if (indent != null) { sb.Append('\n'); sb.Append(next); }
                    WriteString(sb, o[i].Key);
                    sb.Append(indent == null ? ":" : ": ");
                    WriteValue(sb, o[i].Value, indent, next);
                }
                if (indent != null) { sb.Append('\n'); sb.Append(cur); }
                sb.Append('}');
                return;
            }
            System.Collections.IList a = v as System.Collections.IList;
            if (a != null)
            {
                if (a.Count == 0) { sb.Append("[]"); return; }
                sb.Append('[');
                string next = indent == null ? "" : cur + indent;
                for (int i = 0; i < a.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    if (indent != null) { sb.Append('\n'); sb.Append(next); }
                    WriteValue(sb, a[i], indent, next);
                }
                if (indent != null) { sb.Append('\n'); sb.Append(cur); }
                sb.Append(']');
                return;
            }
            WriteString(sb, v.ToString());
        }

        static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        /// <summary>Detects the indent unit a file uses (first indented line), default two spaces.</summary>
        public static string DetectIndent(string text)
        {
            foreach (string line in text.Split('\n'))
            {
                int n = 0;
                while (n < line.Length && (line[n] == ' ' || line[n] == '\t')) n++;
                if (n > 0 && n < line.Length) return line.Substring(0, n);
            }
            return "  ";
        }
    }
}
