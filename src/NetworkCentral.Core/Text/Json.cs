using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace NetworkCentral.Core.Text
{
    public enum JsonKind
    {
        /// <summary>A property or element that is not there. Reading through it is safe and yields nothing.</summary>
        Missing,
        Null,
        Boolean,
        Number,
        String,
        Array,
        Object,
    }

    /// <summary>
    /// A small JSON document model. The plugin runs inside XProtect processes that load their own copies
    /// of the common JSON libraries, so this avoids any version clash. Reading a property that does not
    /// exist returns <see cref="Missing"/> instead of throwing, which keeps parsing code short:
    /// <c>device["uplink"]["deviceId"].Text</c>.
    /// </summary>
    public sealed class Json
    {
        public static readonly Json Missing = new Json(JsonKind.Missing);
        public static readonly Json Null = new Json(JsonKind.Null);
        public static readonly Json True = new Json(JsonKind.Boolean, "true");
        public static readonly Json False = new Json(JsonKind.Boolean, "false");

        private static readonly IReadOnlyList<Json> NoItems = new Json[0];
        private static readonly IReadOnlyList<KeyValuePair<string, Json>> NoProperties = new KeyValuePair<string, Json>[0];

        private readonly string? _text;
        private readonly List<Json>? _items;
        private readonly List<KeyValuePair<string, Json>>? _properties;
        private Dictionary<string, int>? _index;

        private Json(JsonKind kind, string? text = null)
        {
            Kind = kind;
            _text = text;
            if (kind == JsonKind.Array) _items = new List<Json>();
            if (kind == JsonKind.Object) _properties = new List<KeyValuePair<string, Json>>();
        }

        public JsonKind Kind { get; }

        public bool Exists => Kind != JsonKind.Missing;

        public bool IsNullOrMissing => Kind == JsonKind.Missing || Kind == JsonKind.Null;

        /// <summary>The property with this name, or <see cref="Missing"/>.</summary>
        public Json this[string name]
        {
            get
            {
                if (_properties == null) return Missing;
                if (_index == null)
                {
                    _index = new Dictionary<string, int>(StringComparer.Ordinal);
                    for (int i = 0; i < _properties.Count; i++) _index[_properties[i].Key] = i;
                }

                return _index.TryGetValue(name, out int at) ? _properties[at].Value : Missing;
            }
        }

        /// <summary>The element at this position, or <see cref="Missing"/>.</summary>
        public Json this[int index] => _items != null && index >= 0 && index < _items.Count ? _items[index] : Missing;

        public IReadOnlyList<Json> Items => _items ?? NoItems;

        public IReadOnlyList<KeyValuePair<string, Json>> Properties => (IReadOnlyList<KeyValuePair<string, Json>>?)_properties ?? NoProperties;

        /// <summary>The value of a string; null for anything else.</summary>
        public string? Text => Kind == JsonKind.String ? _text : null;

        /// <summary>A string, or a number or boolean written as text. Null for objects, arrays and null.</summary>
        public string? TextOrScalar => Kind == JsonKind.String || Kind == JsonKind.Number || Kind == JsonKind.Boolean ? _text : null;

        public bool? Bool => Kind == JsonKind.Boolean ? _text == "true" : (bool?)null;

        public double? Number => ParseDouble(Kind == JsonKind.Number ? _text : null);

        /// <summary>A number, also accepted when the server sends it as a string ("4.32").</summary>
        public double? NumberLoose => ParseDouble(Kind == JsonKind.Number || Kind == JsonKind.String ? _text : null);

        public long? Long
        {
            get
            {
                double? d = NumberLoose;
                if (d == null || double.IsNaN(d.Value) || double.IsInfinity(d.Value)) return null;
                if (d.Value > long.MaxValue || d.Value < long.MinValue) return null;
                return (long)Math.Truncate(d.Value);
            }
        }

        public int? Int
        {
            get
            {
                long? l = Long;
                return l == null || l.Value > int.MaxValue || l.Value < int.MinValue ? (int?)null : (int)l.Value;
            }
        }

        public static Json Str(string? value) => value == null ? Null : new Json(JsonKind.String, value);

        public static Json Num(long value) => new Json(JsonKind.Number, value.ToString(CultureInfo.InvariantCulture));

        public static Json Num(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return Null;
            return new Json(JsonKind.Number, value.ToString("R", CultureInfo.InvariantCulture));
        }

        public static Json Num(double? value) => value == null ? Null : Num(value.Value);

        public static Json Num(long? value) => value == null ? Null : Num(value.Value);

        public static Json Boolean(bool value) => value ? True : False;

        public static Json Obj() => new Json(JsonKind.Object);

        public static Json Arr() => new Json(JsonKind.Array);

        /// <summary>Adds or replaces a property. Returns this object so calls can be chained.</summary>
        public Json Set(string name, Json value)
        {
            if (_properties == null) throw new InvalidOperationException("Only a JSON object has properties.");
            Json existing = this[name];
            if (existing.Exists)
            {
                _properties[_index![name]] = new KeyValuePair<string, Json>(name, value);
            }
            else
            {
                _properties.Add(new KeyValuePair<string, Json>(name, value));
                _index![name] = _properties.Count - 1;
            }

            return this;
        }

        public Json Set(string name, string? value) => Set(name, Str(value));

        public Json Set(string name, bool value) => Set(name, Boolean(value));

        public Json Set(string name, long value) => Set(name, Num(value));

        public Json Set(string name, long? value) => Set(name, Num(value));

        public Json Set(string name, double? value) => Set(name, Num(value));

        public Json Add(Json value)
        {
            if (_items == null) throw new InvalidOperationException("Only a JSON array has elements.");
            _items.Add(value);
            return this;
        }

        public override string ToString()
        {
            var builder = new StringBuilder();
            Write(builder);
            return builder.ToString();
        }

        public static Json Parse(string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            var reader = new Reader(text);
            reader.SkipWhitespace();
            Json value = reader.ReadValue(0);
            reader.SkipWhitespace();
            if (!reader.AtEnd) throw reader.Error("Unexpected text after the JSON value");
            return value;
        }

        private static double? ParseDouble(string? text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : (double?)null;
        }

        private void Write(StringBuilder b)
        {
            switch (Kind)
            {
                case JsonKind.Missing:
                case JsonKind.Null:
                    b.Append("null");
                    break;
                case JsonKind.Boolean:
                case JsonKind.Number:
                    b.Append(_text);
                    break;
                case JsonKind.String:
                    WriteString(b, _text!);
                    break;
                case JsonKind.Array:
                    b.Append('[');
                    for (int i = 0; i < _items!.Count; i++)
                    {
                        if (i > 0) b.Append(',');
                        _items[i].Write(b);
                    }

                    b.Append(']');
                    break;
                case JsonKind.Object:
                    b.Append('{');
                    bool first = true;
                    foreach (var p in _properties!)
                    {
                        if (p.Value.Kind == JsonKind.Missing) continue;
                        if (!first) b.Append(',');
                        first = false;
                        WriteString(b, p.Key);
                        b.Append(':');
                        p.Value.Write(b);
                    }

                    b.Append('}');
                    break;
            }
        }

        private static void WriteString(StringBuilder b, string s)
        {
            b.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': b.Append("\\\""); break;
                    case '\\': b.Append("\\\\"); break;
                    case '\n': b.Append("\\n"); break;
                    case '\r': b.Append("\\r"); break;
                    case '\t': b.Append("\\t"); break;
                    case '\b': b.Append("\\b"); break;
                    case '\f': b.Append("\\f"); break;
                    default:
                        if (c < 0x20 || c == (char)0x2028 || c == (char)0x2029)
                        {
                            b.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            b.Append(c);
                        }

                        break;
                }
            }

            b.Append('"');
        }

        private sealed class Reader
        {
            private const int MaxDepth = 128;
            private readonly string _s;
            private int _i;

            public Reader(string s)
            {
                _s = s;
            }

            public bool AtEnd => _i >= _s.Length;

            public FormatException Error(string message) => new FormatException(message + " at position " + _i.ToString(CultureInfo.InvariantCulture) + ".");

            public void SkipWhitespace()
            {
                while (_i < _s.Length && (_s[_i] == ' ' || _s[_i] == '\t' || _s[_i] == '\n' || _s[_i] == '\r' || _s[_i] == (char)0xFEFF)) _i++;
            }

            public Json ReadValue(int depth)
            {
                if (depth > MaxDepth) throw Error("The JSON is nested too deeply");
                if (AtEnd) throw Error("Unexpected end of JSON");
                char c = _s[_i];
                switch (c)
                {
                    case '{': return ReadObject(depth);
                    case '[': return ReadArray(depth);
                    case '"': return new Json(JsonKind.String, ReadString());
                    case 't': Expect("true"); return True;
                    case 'f': Expect("false"); return False;
                    case 'n': Expect("null"); return Null;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9')) return ReadNumber();
                        throw Error("Unexpected character '" + c + "'");
                }
            }

            private void Expect(string word)
            {
                if (string.CompareOrdinal(_s, _i, word, 0, word.Length) != 0) throw Error("Expected " + word);
                _i += word.Length;
            }

            private Json ReadObject(int depth)
            {
                var obj = new Json(JsonKind.Object);
                _i++;
                SkipWhitespace();
                if (!AtEnd && _s[_i] == '}')
                {
                    _i++;
                    return obj;
                }

                while (true)
                {
                    SkipWhitespace();
                    if (AtEnd || _s[_i] != '"') throw Error("Expected a property name");
                    string name = ReadString();
                    SkipWhitespace();
                    if (AtEnd || _s[_i] != ':') throw Error("Expected ':'");
                    _i++;
                    SkipWhitespace();
                    obj.Set(name, ReadValue(depth + 1));
                    SkipWhitespace();
                    if (AtEnd) throw Error("Unexpected end of JSON");
                    if (_s[_i] == ',')
                    {
                        _i++;
                        continue;
                    }

                    if (_s[_i] == '}')
                    {
                        _i++;
                        return obj;
                    }

                    throw Error("Expected ',' or '}'");
                }
            }

            private Json ReadArray(int depth)
            {
                var arr = new Json(JsonKind.Array);
                _i++;
                SkipWhitespace();
                if (!AtEnd && _s[_i] == ']')
                {
                    _i++;
                    return arr;
                }

                while (true)
                {
                    SkipWhitespace();
                    arr.Add(ReadValue(depth + 1));
                    SkipWhitespace();
                    if (AtEnd) throw Error("Unexpected end of JSON");
                    if (_s[_i] == ',')
                    {
                        _i++;
                        continue;
                    }

                    if (_s[_i] == ']')
                    {
                        _i++;
                        return arr;
                    }

                    throw Error("Expected ',' or ']'");
                }
            }

            private string ReadString()
            {
                _i++; // opening quote
                StringBuilder? b = null;
                int start = _i;
                while (true)
                {
                    if (AtEnd) throw Error("Unterminated string");
                    char c = _s[_i];
                    if (c == '"')
                    {
                        string result = b == null ? _s.Substring(start, _i - start) : b.Append(_s, start, _i - start).ToString();
                        _i++;
                        return result;
                    }

                    if (c == '\\')
                    {
                        b ??= new StringBuilder();
                        b.Append(_s, start, _i - start);
                        _i++;
                        if (AtEnd) throw Error("Unterminated escape");
                        char e = _s[_i++];
                        switch (e)
                        {
                            case '"': b.Append('"'); break;
                            case '\\': b.Append('\\'); break;
                            case '/': b.Append('/'); break;
                            case 'b': b.Append('\b'); break;
                            case 'f': b.Append('\f'); break;
                            case 'n': b.Append('\n'); break;
                            case 'r': b.Append('\r'); break;
                            case 't': b.Append('\t'); break;
                            case 'u':
                                if (_i + 4 > _s.Length) throw Error("Bad \\u escape");
                                if (!int.TryParse(_s.Substring(_i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code)) throw Error("Bad \\u escape");
                                b.Append((char)code);
                                _i += 4;
                                break;
                            default:
                                throw Error("Unknown escape '\\" + e + "'");
                        }

                        start = _i;
                        continue;
                    }

                    if (c < 0x20) throw Error("Control character in string");
                    _i++;
                }
            }

            private Json ReadNumber()
            {
                int start = _i;
                if (_s[_i] == '-') _i++;
                while (!AtEnd && ((_s[_i] >= '0' && _s[_i] <= '9') || _s[_i] == '.' || _s[_i] == 'e' || _s[_i] == 'E' || _s[_i] == '+' || _s[_i] == '-')) _i++;
                string text = _s.Substring(start, _i - start);
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) throw Error("Bad number '" + text + "'");
                return new Json(JsonKind.Number, text);
            }
        }
    }
}
