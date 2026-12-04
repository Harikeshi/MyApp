using System.Globalization;
using System.Text;

namespace MyApp.AiChatApi.Services;

/// <summary>
/// Читает JSON вызова create_files ({"files":[{"path":"...","content":"..."}]}) даже если он оборван посередине
/// (ответ упёрся в лимит длины). Целые файлы возвращаются как есть, а последний, недописанный, — с тем текстом,
/// который успел прийти, и пометкой Complete = false. Раньше такой файл выбрасывался, и при одном большом файле
/// весь ответ (все его токены) пропадал.
/// </summary>
public static class PartialFilesParser
{
    public sealed record Item(string Path, string Content, bool Append, bool Complete);

    public static List<Item> Parse(string json)
    {
        var items = new List<Item>();
        var reader = new Reader(json);

        reader.SkipWhitespace();
        if (!reader.Is('{')) return items;
        reader.Advance();

        while (true)
        {
            reader.SkipWhitespace();
            if (reader.End || reader.Is('}')) return items;
            if (reader.Is(',')) { reader.Advance(); continue; }
            if (!reader.Is('"')) return items;

            if (!reader.ReadString(out var key)) return items;
            reader.SkipWhitespace();
            if (!reader.Is(':')) return items;
            reader.Advance();
            reader.SkipWhitespace();
            if (reader.End) return items;

            if (key == "files" && reader.Is('['))
            {
                if (!ReadFiles(reader, items)) return items;
            }
            else if (!reader.SkipValue())
            {
                return items;
            }
        }
    }

    /// <summary>false — текст закончился раньше конца массива.</summary>
    private static bool ReadFiles(Reader reader, List<Item> items)
    {
        reader.Advance(); // [
        while (true)
        {
            reader.SkipWhitespace();
            if (reader.End) return false;
            if (reader.Is(']')) { reader.Advance(); return true; }
            if (reader.Is(',')) { reader.Advance(); continue; }

            if (reader.Is('{'))
            {
                if (!ReadFile(reader, items)) return false;
            }
            else if (!reader.SkipValue())
            {
                return false;
            }
        }
    }

    /// <summary>false — объект файла не закрыт (текст оборвался внутри него).</summary>
    private static bool ReadFile(Reader reader, List<Item> items)
    {
        reader.Advance(); // {
        string? path = null;
        string? content = null;
        var append = false;
        var contentComplete = true;
        var finished = false;

        while (true)
        {
            reader.SkipWhitespace();
            if (reader.End) break;
            if (reader.Is('}')) { reader.Advance(); finished = true; break; }
            if (reader.Is(',')) { reader.Advance(); continue; }
            if (!reader.Is('"')) break;
            if (!reader.ReadString(out var key)) break;

            reader.SkipWhitespace();
            if (!reader.Is(':')) break;
            reader.Advance();
            reader.SkipWhitespace();
            if (reader.End) break;

            if ((key == "path" || key == "content") && reader.Is('"'))
            {
                var complete = reader.ReadString(out var value);
                if (key == "path")
                {
                    if (!complete) break;      // имя файла не дописано: такой файл не сохраняем
                    path = value;
                }
                else
                {
                    content = value;
                    if (!complete) { contentComplete = false; break; }
                }
            }
            else if (key == "append")
            {
                if (!reader.ReadLiteral(out var literal)) break;
                append = literal == "true";
            }
            else if (!reader.SkipValue())
            {
                break;
            }
        }

        if (path is not null && content is not null && (content.Length > 0 || finished))
            items.Add(new Item(path, content, append, finished && contentComplete));

        return finished;
    }

    private sealed class Reader(string text)
    {
        private int _i;

        public bool End => _i >= text.Length;

        public bool Is(char c) => _i < text.Length && text[_i] == c;

        public void Advance() => _i++;

        public void SkipWhitespace()
        {
            while (_i < text.Length && char.IsWhiteSpace(text[_i])) _i++;
        }

        /// <summary>Читает строку JSON, начиная с открывающей кавычки. false — строка не закрыта (в value то, что пришло).</summary>
        public bool ReadString(out string value)
        {
            var sb = new StringBuilder();
            _i++; // открывающая кавычка

            while (_i < text.Length)
            {
                var c = text[_i];
                if (c == '"')
                {
                    _i++;
                    value = sb.ToString();
                    return true;
                }

                if (c != '\\')
                {
                    sb.Append(c);
                    _i++;
                    continue;
                }

                if (_i + 1 >= text.Length) break;   // оборвалось сразу после «\»

                var escaped = text[_i + 1];
                switch (escaped)
                {
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case 'r': sb.Append('\r'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (_i + 6 > text.Length ||
                            !ushort.TryParse(text.AsSpan(_i + 2, 4), NumberStyles.AllowHexSpecifier,
                                CultureInfo.InvariantCulture, out var code))
                        {
                            _i = text.Length;
                            value = Trim(sb);
                            return false;
                        }

                        sb.Append((char)code);
                        _i += 6;
                        continue;
                    default: sb.Append(escaped); break;   // \" \\ \/
                }

                _i += 2;
            }

            _i = text.Length;
            value = Trim(sb);
            return false;
        }

        /// <summary>true, false, null, число. false — токен упирается в конец текста (мог прийти не весь).</summary>
        public bool ReadLiteral(out string literal)
        {
            var start = _i;
            while (_i < text.Length && ",}] \t\r\n".IndexOf(text[_i]) < 0) _i++;
            literal = text[start.._i];
            return _i < text.Length && literal.Length > 0;
        }

        public bool SkipValue()
        {
            if (End) return false;

            var c = text[_i];
            if (c == '"') return ReadString(out _);

            if (c is '{' or '[')
            {
                var depth = 0;
                while (_i < text.Length)
                {
                    c = text[_i];
                    if (c == '"')
                    {
                        if (!ReadString(out _)) return false;
                        continue;
                    }

                    _i++;
                    if (c is '{' or '[')
                    {
                        depth++;
                    }
                    else if (c is '}' or ']')
                    {
                        depth--;
                        if (depth == 0) return true;
                    }
                }

                return false;
            }

            return ReadLiteral(out _);
        }

        /// <summary>Обрыв посреди суррогатной пары (эмодзи) оставил бы в файле «битый» символ: убираем его.</summary>
        private static string Trim(StringBuilder sb)
        {
            if (sb.Length > 0 && char.IsHighSurrogate(sb[^1])) sb.Length--;
            return sb.ToString();
        }
    }
}
