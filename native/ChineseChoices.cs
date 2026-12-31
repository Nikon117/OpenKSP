// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenKSP
{
    // Called only by the private zh-cn fallback generated from the matching
    // stock dictionary. Unknown templates and ordinary substitutions stay in KSP.
    public static class ChineseChoices
    {
        static int Metadata(string text)
        {
            for (int i = text.Length - 2; i >= 0; --i)
                if (text[i] == '^' && "MmFfNnPpXx".IndexOf(text[i + 1]) >= 0) return i;
            return -1;
        }

        static string Name(string raw, bool verbatim, bool terminal = false)
        {
            if (String.IsNullOrEmpty(raw)) return "";
            // Values have no positional arguments of their own. A placeholder
            // in a name must never recurse back into the outer format call.
            if (raw.IndexOf("<<", StringComparison.Ordinal) >= 0)
            {
                raw = Regex.Replace(raw, @" ?<<(?:[Xx]:)?[0-9]+>>(?= |$)|<<(?:[Xx]:)?[0-9]+>>", "");
                raw = Regex.Replace(raw, @"<<([A-Za-z]+)>>", "$1");
            }
            if (verbatim) return raw;
            if (terminal && raw.EndsWith(" ", StringComparison.Ordinal)) raw = raw.Substring(0, raw.Length - 1);
            // Only the last grammatical marker affects a normal name.
            int i = Metadata(raw);
            if (i >= 0)
            {
                int end = raw.IndexOf(' ', i);
                raw = end < 0 ? raw.Substring(0, i) : raw.Remove(i, end - i);
            }
            return raw.IndexOf("  ", StringComparison.Ordinal) < 0 ? raw : Regex.Replace(raw, " +", " ");
        }

        public static string RawPair(string template, List<string> values, string locale, bool available)
        {
            if (available || locale != "zh-cn" || template == null ||
                values == null || values.Count < 1) return null;
            if (template == "<<X:1>> <<X:2>>" && values.Count >= 2)
                return String.Concat(Name(values[0], true), " ", Name(values[1], true));
            if (template == "<<g:2,1>>" && values.Count >= 2)
                return String.Concat(Name(values[0], false), "的", Name(values[1], false, true));
            if (template.IndexOf("<<1^n>>", StringComparison.Ordinal) < 0) return null;
            string rest = template.Replace("<<1^n>>", "");
            if (values.Count >= 2) rest = rest.Replace("<<2>>", "");
            if (rest.IndexOf("<<", StringComparison.Ordinal) >= 0) return null;
            return Regex.Replace(template, @"<<1\^n>>|<<2>>", match =>
                Name(values[match.Value == "<<2>>" ? 1 : 0], false));
        }

        public static string Names(string template, List<string> values)
        {
            if (values.Count >= 2 && template.IndexOf("<<g:2,1>>", StringComparison.Ordinal) >= 0)
                template = template.Replace("<<g:2,1>>", "<<1>>的<<2>>");
            return template;
        }

        // An expanded selector can still contain an ordinary name or key.
        // Leave the regular placeholder path to KSP unless a value needs
        // desktop whitespace or metadata treatment. Never edit the shared
        // List returned by ReplaceTags.
        public static string Words(string expanded, string template, List<string> values)
        {
            if (expanded == template || values == null || expanded == null ||
                expanded.IndexOf("<<", StringComparison.Ordinal) < 0) return null;
            bool special = false;
            foreach (string s in values)
                if (!String.IsNullOrEmpty(s) && (s.IndexOf('^') >= 0 ||
                    s.IndexOf("<<", StringComparison.Ordinal) >= 0 ||
                    s.IndexOf("  ", StringComparison.Ordinal) >= 0 ||
                    s.StartsWith(" ", StringComparison.Ordinal) || s.EndsWith(" ", StringComparison.Ordinal)))
                { special = true; break; }
            if (!special || Regex.Replace(expanded, @"<<[1-9]>>", "").Contains("<<")) return null;
            bool missing = false;
            string display = Regex.Replace(expanded, @"<<([1-9])>>", m =>
            {
                int index = m.Value[2] - '1';
                if (index >= values.Count) { missing = true; return ""; }
                bool atEnd = m.Index + m.Length + 1 >= expanded.Length &&
                    template.LastIndexOf(m.Value, StringComparison.Ordinal) >= template.Length - m.Length - 1;
                string word = Name(values[index], false, atEnd);
                return template.Contains("$s") ? Name(word, false) : word;
            });
            return missing ? null : Regex.Replace(display, " +", " ");
        }

        // The selector distinguishes a numeric zero, a unit and all other
        // magnitudes. A nonnumeric nonempty value is one item (including False).
        static double Quantity(string value, out string literal)
        {
            literal = null;
            if (String.IsNullOrEmpty(value)) return 0;
            int marker = Metadata(value);
            if (marker > 0) value = value.Substring(0, marker);
            value = value.Trim();
            if (value.Length == 0) return 0;
            int start = 0;
            bool word = false;
            while (start < value.Length && (value[start] < '0' || value[start] > '9'))
            {
                if (Char.IsLetter(value[start])) word = true;
                ++start;
            }
            if (start == value.Length) return 1;
            if (start > 0 && value[start - 1] == '.') --start;
            int end = start;
            bool fraction = false;
            while (end < value.Length)
            {
                char c = value[end];
                if (c == '.' && !fraction) fraction = true;
                else if (c < '0' || c > '9') break;
                ++end;
            }
            if (start > 0 && (value[start - 1] == '-' || value[start - 1] == '+')) --start;
            double n;
            string digits = value.Substring(start, end - start);
            if (!Double.TryParse(digits,
                    NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out n) || Double.IsNaN(n) || Double.IsInfinity(n)) return 1;
            // A key such as "Keypad 0" is present even though its label ends
            // in a zero. A bare numeric zero selects the empty settings label.
            if (n == 0 && word) return 1;
            if (word || (end < value.Length && value[end] != ',')) literal = digits;
            return n;
        }

        public static string Resolve(string template, List<string> values, string token, int index)
        {
            if (index < 1 || values.Count < index || template.IndexOf(token, StringComparison.Ordinal) < 0)
                return template;
            int begin = token.IndexOf('[') + 1;
            var forms = token.Substring(begin, token.Length - begin - 3).Split('/');
            string raw = values[index - 1];
            string literal;
            double number = Quantity(raw, out literal);
            double magnitude = Math.Abs(number);
            string result;
            if (forms.Length == 1) result = forms[0];
            else if (forms.Length == 2)
            {
                result = magnitude == 1 ? forms[0] : forms[1];
                if (forms[0] == ", " && forms[1].Length == 0)
                    template = template.Replace(" " + token + " ", " " + token);
            }
            else if (forms.Length == 3)
            {
                // An extra opening bracket in the original missions string
                // makes the desktop grammar choose the last form at all counts.
                result = forms[0].StartsWith("[", StringComparison.Ordinal)
                    ? forms[2] : forms[magnitude == 0 ? 0 : magnitude == 1 ? 1 : 2];
            }
            else if (forms.Length == 4 && forms[0].Length == 0 && forms[1] == forms[2] && forms[3].Length == 0)
                result = forms[2] + "/";
            else return template;
            if (result.IndexOf("%d", StringComparison.Ordinal) >= 0 || result.IndexOf("$d", StringComparison.Ordinal) >= 0)
            {
                double rounded = Math.Round(number, MidpointRounding.AwayFromZero);
                string count = literal ?? (number < 0 && rounded == 0 ? "-0" :
                    rounded.ToString("0", CultureInfo.InvariantCulture));
                result = result.Replace("%d", number == 1 ? "一" : number == 2 ? "两" : count)
                               .Replace("$d", count);
            }
            result = result.Replace("$s", "<<" + index.ToString(CultureInfo.InvariantCulture) + ">>");
            return template.Replace(token, result);
        }
    }
}
