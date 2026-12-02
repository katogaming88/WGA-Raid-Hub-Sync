using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Sync;

/// <summary>The saved file isn't the Lua table text the game writes.</summary>
internal sealed class LuaParseException(string message) : Exception(message);

/// <summary>
/// Reads the assignments in a World of Warcraft saved-variables file (WTF\Account\NAME\SavedVariables\Addon.lua):
/// <c>RCPL_DB = { ["key"] = value, 1, 2, -- [1] ... }</c>. Only the plain data the game writes: tables, strings,
/// numbers, booleans and nil. Nothing is run. A table whose keys are exactly 1..n is a JSON array, any other is an
/// object, and a nil value is simply absent, as in Lua.
/// </summary>
internal static class LuaTable
{
    private const int MaxDepth = 50;

    public static Dictionary<string, JsonNode?> Parse(string text) => new Parser(text).Assignments();

    private sealed class Parser(string text)
    {
        private int pos;

        private LuaParseException Fail(string what)
        {
            var line = 1 + text.AsSpan(0, Math.Min(pos, text.Length)).Count('\n');
            return new LuaParseException($"{what} at line {line}");
        }

        public Dictionary<string, JsonNode?> Assignments()
        {
            var result = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
            while (true)
            {
                SkipSpace();
                if (pos >= text.Length) return result;
                var name = Identifier() ?? throw Fail("Expected a variable name");
                SkipSpace();
                Expect('=');
                result[name] = Value(0);
                SkipSpace();
                if (pos < text.Length && text[pos] == ';') pos++;
            }
        }

        private void SkipSpace()
        {
            while (pos < text.Length)
            {
                var c = text[pos];
                if (char.IsWhiteSpace(c)) pos++;
                else if (c == '-' && pos + 1 < text.Length && text[pos + 1] == '-')
                {
                    pos += 2;
                    if (pos + 1 < text.Length && text[pos] == '[' && text[pos + 1] == '[')
                    {
                        var end = text.IndexOf("]]", pos + 2, StringComparison.Ordinal);
                        if (end < 0) throw Fail("A comment is never closed");
                        pos = end + 2;
                    }
                    else
                    {
                        var end = text.IndexOf('\n', pos);
                        pos = end < 0 ? text.Length : end + 1;
                    }
                }
                else return;
            }
        }

        private void Expect(char c)
        {
            if (pos >= text.Length || text[pos] != c) throw Fail($"Expected '{c}'");
            pos++;
        }

        private string? Identifier()
        {
            var start = pos;
            while (pos < text.Length && (char.IsAsciiLetterOrDigit(text[pos]) || text[pos] == '_') && !(pos == start && char.IsAsciiDigit(text[pos]))) pos++;
            return pos == start ? null : text[start..pos];
        }

        private JsonNode? Value(int depth)
        {
            SkipSpace();
            if (pos >= text.Length) throw Fail("A value is missing");
            var c = text[pos];
            if (c == '{') return Table(depth + 1);
            if (c is '"' or '\'') return JsonValue.Create(String());
            if (c == '-' || char.IsAsciiDigit(c) || c == '.') return Number();
            var word = Identifier();
            switch (word)
            {
                case "true": return JsonValue.Create(true);
                case "false": return JsonValue.Create(false);
                case "nil": return null;
                default: throw Fail($"Unexpected '{word ?? c.ToString()}'");
            }
        }

        private JsonNode Table(int depth)
        {
            if (depth > MaxDepth) throw Fail("Tables are nested too deeply");
            Expect('{');
            var entries = new Dictionary<string, (bool Positional, long Index, JsonNode? Value)>(StringComparer.Ordinal);
            var order = new List<string>();
            long next = 1;
            void Add(string key, bool positional, long index, JsonNode? value)
            {
                if (value is null) { entries.Remove(key); order.Remove(key); return; } // nil: not there
                if (!entries.ContainsKey(key)) order.Add(key);
                entries[key] = (positional, index, value);
            }
            while (true)
            {
                SkipSpace();
                if (pos >= text.Length) throw Fail("A table is never closed");
                if (text[pos] == '}') { pos++; break; }
                if (text[pos] == '[')
                {
                    pos++;
                    var key = Value(depth);
                    SkipSpace();
                    Expect(']');
                    SkipSpace();
                    Expect('=');
                    var value = Value(depth);
                    var (text1, index) = KeyOf(key);
                    Add(text1, index is not null, index ?? 0, value);
                }
                else if (NameKey() is { } name)
                {
                    Add(name, false, 0, Value(depth));
                }
                else
                {
                    var value = Value(depth);
                    Add(next.ToString(CultureInfo.InvariantCulture), true, next, value);
                    next++;
                }
                SkipSpace();
                if (pos < text.Length && (text[pos] == ',' || text[pos] == ';')) pos++;
            }

            // Keys exactly 1..n (in any order of writing) make an array.
            var positional = entries.Values.Where(e => e.Positional).Select(e => e.Index).Order().ToList();
            if (entries.Count > 0 && positional.Count == entries.Count && positional.Select((index, i) => index == i + 1).All(x => x))
            {
                var array = new JsonArray();
                foreach (var e in entries.Values.OrderBy(e => e.Index)) array.Add(e.Value);
                return array;
            }
            var obj = new JsonObject();
            foreach (var key in order) obj[key] = entries[key].Value;
            return obj;
        }

        /// <summary>"name = value" (a plain name followed by '=', but not '=='). Moves past the '=' when it is one.</summary>
        private string? NameKey()
        {
            var save = pos;
            var name = Identifier();
            if (name is null) { pos = save; return null; }
            SkipSpace();
            if (pos < text.Length && text[pos] == '=' && !(pos + 1 < text.Length && text[pos + 1] == '='))
            {
                pos++;
                return name;
            }
            pos = save;
            return null;
        }

        /// <summary>A bracketed key: a string, or a whole number (which counts for arrays).</summary>
        private (string Text, long? Index) KeyOf(JsonNode? key)
        {
            if (key is JsonValue v)
            {
                if (v.TryGetValue<string>(out var s)) return (s, null);
                if (v.TryGetValue<long>(out var l)) return (l.ToString(CultureInfo.InvariantCulture), l);
                if (v.TryGetValue<double>(out var d)) return (d.ToString("R", CultureInfo.InvariantCulture), null);
                if (v.TryGetValue<bool>(out var b)) return (b ? "true" : "false", null);
            }
            throw Fail("A table key isn't a string or a number");
        }

        private JsonNode Number()
        {
            var start = pos;
            if (text[pos] == '-') pos++;
            while (pos < text.Length && (char.IsAsciiDigit(text[pos]) || text[pos] is '.' or 'e' or 'E'
                   || (text[pos] is '+' or '-' && text[pos - 1] is 'e' or 'E'))) pos++;
            var token = text[start..pos];
            if (long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole)) return JsonValue.Create(whole);
            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)) return JsonValue.Create(number);
            pos = start;
            throw Fail($"'{token}' isn't a number");
        }

        /// <summary>A quoted string. Escapes as Lua reads them; "\ddd" is one byte, so several of them can spell one UTF-8 letter.</summary>
        private string String()
        {
            var quote = text[pos++];
            var bytes = new List<byte>();
            while (true)
            {
                if (pos >= text.Length) throw Fail("A string is never closed");
                var c = text[pos++];
                if (c == quote) return Encoding.UTF8.GetString([.. bytes]);
                if (c == '\n') throw Fail("A string runs onto a new line");
                if (c != '\\') { bytes.AddRange(Encoding.UTF8.GetBytes(char.IsHighSurrogate(c) ? SurrogatePair(c) : c.ToString())); continue; }
                if (pos >= text.Length) throw Fail("A string is never closed");
                var e = text[pos++];
                switch (e)
                {
                    case 'n': bytes.Add((byte)'\n'); break;
                    case 'r': bytes.Add((byte)'\r'); break;
                    case 't': bytes.Add((byte)'\t'); break;
                    case 'a': bytes.Add(7); break;
                    case 'b': bytes.Add(8); break;
                    case 'f': bytes.Add(12); break;
                    case 'v': bytes.Add(11); break;
                    case '\n': bytes.Add((byte)'\n'); break;
                    case 'x':
                        if (pos + 2 > text.Length || !byte.TryParse(text.AsSpan(pos, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex)) throw Fail("A \\x escape needs two hex digits");
                        bytes.Add(hex); pos += 2; break;
                    default:
                        if (char.IsAsciiDigit(e))
                        {
                            var digits = 1;
                            var value = e - '0';
                            while (digits < 3 && pos < text.Length && char.IsAsciiDigit(text[pos])) { value = value * 10 + (text[pos++] - '0'); digits++; }
                            if (value > 255) throw Fail("A decimal escape is over 255");
                            bytes.Add((byte)value);
                        }
                        else bytes.AddRange(Encoding.UTF8.GetBytes(e.ToString())); // \" \\ \' and anything else: the character
                        break;
                }
            }
        }

        /// <summary>A character outside the Basic Multilingual Plane arrives as two UTF-16 halves; take both.</summary>
        private string SurrogatePair(char high)
        {
            if (char.IsHighSurrogate(high) && pos < text.Length && char.IsLowSurrogate(text[pos])) return high.ToString() + text[pos++];
            return high.ToString();
        }
    }
}
