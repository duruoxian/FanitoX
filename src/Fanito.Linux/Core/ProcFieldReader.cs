using System.Globalization;

namespace Fanito.Core;

/// <summary>Walks procfs whitespace-separated fields without allocating a string for every column.</summary>
internal ref struct ProcFieldReader(ReadOnlySpan<char> text)
{
    private ReadOnlySpan<char> _remaining = text;

    public bool TryRead(out ReadOnlySpan<char> field)
    {
        _remaining = _remaining.TrimStart();
        if (_remaining.IsEmpty)
        {
            field = default;
            return false;
        }

        int end = 0;
        while (end < _remaining.Length && !char.IsWhiteSpace(_remaining[end]))
            end++;
        field = _remaining[..end];
        _remaining = _remaining[end..];
        return true;
    }

    public bool TryReadInt64(out long value)
    {
        value = 0;
        return TryRead(out var field)
               && long.TryParse(field, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    public bool Skip(int count)
    {
        for (int i = 0; i < count; i++)
            if (!TryRead(out _))
                return false;
        return true;
    }
}
