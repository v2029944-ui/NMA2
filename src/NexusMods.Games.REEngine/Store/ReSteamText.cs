using System.Text;
using System.Text.Unicode;

namespace NexusMods.Games.REEngine;

/// <summary>
/// A bounded reader for the quoted, text KeyValues subset used by Steam's local indices.
/// No includes, conditional directives or external resources. Skipped fields are never decoded into strings.
/// </summary>
internal sealed class ReSteamText
{
    private const int MaxDepth = 16;
    private const int MaxFields = 32_768;
    private const int MaxTokenBytes = 16_384;
    private readonly ReadOnlyMemory<byte> _bytes;
    private readonly CancellationToken _token;
    private int _offset;
    private int _depth;
    private int _fields;

    internal ReSteamText(ReadOnlyMemory<byte> bytes, string root, CancellationToken token)
    {
        _bytes = bytes;
        _token = token;
        token.ThrowIfCancellationRequested();
        if (!Utf8.IsValid(bytes.Span)) throw new FormatException();
        if (bytes.Span.StartsWith("\uFEFF"u8)) _offset = 3;
        if (!ReadText().Equals(root, StringComparison.OrdinalIgnoreCase)) throw new FormatException();
        Open();
    }

    internal bool IsObject => Peek() == '{';

    internal void Open()
    {
        if (!IsObject) throw new FormatException();
        if (++_depth > MaxDepth) throw new OverflowException();
        _offset++;
    }

    internal string? NextKey()
    {
        if (EndOfObject()) return null;
        var key = ReadText();
        if (key.Length == 0 || key[0] is '#' or '[') throw new FormatException();
        return key;
    }

    internal string ReadText()
    {
        var raw = ReadToken();
        // All retained numeric fields, keys and local paths can only require escaped backslashes.
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\\' && (++i >= raw.Length || raw[i] != '\\')) throw new FormatException();
        }
        return Encoding.UTF8.GetString(raw).Replace("\\\\", "\\", StringComparison.Ordinal);
    }

    internal void SkipValue()
    {
        if (!IsObject)
        {
            ReadToken();
            return;
        }

        Open();
        while (!EndOfObject())
        {
            ReadToken();
            SkipValue();
        }
    }

    private bool EndOfObject()
    {
        _token.ThrowIfCancellationRequested();
        if (Peek() != '}')
        {
            if (++_fields > MaxFields) throw new OverflowException();
            return false;
        }
        _offset++;
        if (--_depth == 0 && Peek() != -1) throw new FormatException();
        return true;
    }

    private ReadOnlySpan<byte> ReadToken()
    {
        if (Peek() != '"') throw new FormatException();
        var bytes = _bytes.Span;
        var start = ++_offset;
        while (_offset < bytes.Length)
        {
            if (_offset - start > MaxTokenBytes) throw new OverflowException();
            var value = bytes[_offset++];
            if (value == '"') return bytes[start..(_offset - 1)];
            if (value < 0x20) throw new FormatException();
            if (value != '\\') continue;
            if (_offset == bytes.Length || bytes[_offset] < 0x20) throw new FormatException();
            _offset++;
        }

        throw new FormatException();
    }

    private int Peek()
    {
        var bytes = _bytes.Span;
        while (_offset < bytes.Length)
        {
            var value = bytes[_offset];
            if (value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                _offset++;
                continue;
            }
            if (!bytes[_offset..].StartsWith("//"u8)) return value;
            var end = bytes[_offset..].IndexOfAny((byte)'\r', (byte)'\n');
            _offset = end < 0 ? bytes.Length : _offset + end;
        }

        return -1;
    }
}
