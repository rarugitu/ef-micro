using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace Rarugitu.EfMicro.Query;

/// <summary>
/// The parameter values of one execution, in extraction order (then the values computed per execution). Names come from
/// the query shape and are usually shared with the cached shape, so an execution allocates only the values array.
/// Lookups compare references first (plans use the same name instances), then ordinally; queries have few parameters.
/// </summary>
internal sealed class ParameterValues : IReadOnlyDictionary<string, object?>
{
    private string[] _names;
    private object?[] _values;
    private int _count;
    private bool _ownsNames;

    /// <param name="names">The names; entries past <paramref name="count"/> are names expected to be added with <see cref="Set"/>.</param>
    /// <param name="values">The values, at least as long as <paramref name="names"/>.</param>
    /// <param name="count">The number of values present.</param>
    public ParameterValues(string[] names, object?[] values, int count)
    {
        _names = names;
        _values = values;
        _count = count;
    }

    /// <summary>Copies extracted values (the uncached path).</summary>
    public static ParameterValues From(Dictionary<string, object?> values, int extraCapacity = 0)
    {
        var names = new string[values.Count + extraCapacity];
        var array = new object?[names.Length];
        var i = 0;
        foreach (var (name, value) in values)
        {
            names[i] = name;
            array[i++] = value;
        }

        return new ParameterValues(names, array, values.Count) { _ownsNames = true };
    }

    public int Count => _count;

    public object? this[string key] => TryGetValue(key, out var value) ? value : throw new KeyNotFoundException(key);

    public IEnumerable<string> Keys
    {
        get
        {
            for (var i = 0; i < _count; i++)
            {
                yield return _names[i];
            }
        }
    }

    public IEnumerable<object?> Values
    {
        get
        {
            for (var i = 0; i < _count; i++)
            {
                yield return _values[i];
            }
        }
    }

    public bool ContainsKey(string key) => IndexOf(key) >= 0;

    public bool TryGetValue(string key, [MaybeNullWhen(false)] out object? value)
    {
        var index = IndexOf(key);
        if (index < 0)
        {
            value = null;
            return false;
        }

        value = _values[index];
        return true;
    }

    /// <summary>Sets a value, adding the name when it is not present (values computed per execution).</summary>
    public void Set(string name, object? value)
    {
        var index = IndexOf(name);
        if (index >= 0)
        {
            _values[index] = value;
            return;
        }

        if (_count < _names.Length && string.Equals(_names[_count], name, StringComparison.Ordinal))
        {
            _values[_count++] = value;
            return;
        }

        if (!_ownsNames || _count == _names.Length)
        {
            var size = Math.Max(_count + 1, _names.Length);
            var names = new string[size];
            Array.Copy(_names, names, _count);
            var values = new object?[size];
            Array.Copy(_values, values, _count);
            _names = names;
            _values = values;
            _ownsNames = true;
        }

        _names[_count] = name;
        _values[_count++] = value;
    }

    /// <summary>
    /// Reads the values of the given collection parameters that may give something else when they are read again (a lazy
    /// sequence, a concurrent collection) into arrays. The values of a list are needed several times: for the SQL text, the
    /// key it is cached under and the parameters. Arrays and lists, the usual case, are left alone.
    /// </summary>
    public void CopySequences(string[] names)
    {
        foreach (var name in names)
        {
            var index = IndexOf(name);
            if (index >= 0 && _values[index] is IEnumerable sequence and not (IList or string))
            {
                _values[index] = sequence.Cast<object?>().ToArray();
            }
        }
    }

    private int IndexOf(string key)
    {
        var names = _names;
        for (var i = 0; i < _count; i++)
        {
            if (ReferenceEquals(names[i], key))
            {
                return i;
            }
        }

        for (var i = 0; i < _count; i++)
        {
            if (string.Equals(names[i], key, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    public IEnumerator<KeyValuePair<string, object?>> GetEnumerator()
    {
        for (var i = 0; i < _count; i++)
        {
            yield return new KeyValuePair<string, object?>(_names[i], _values[i]);
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
