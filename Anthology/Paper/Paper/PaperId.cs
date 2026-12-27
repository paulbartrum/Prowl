// This file is part of the Prowl Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Prowl.PaperUI;

/// <summary>
/// Identifies an element among its siblings. Converts from a string, and an interpolated string such as
/// <c>$"{id}_row_{i}"</c> passed as a PaperId doesn't allocate, once the same ID has been used recently on the
/// same thread. The full name is only put together when something reads it.
/// </summary>
[InterpolatedStringHandler]
public struct PaperId : IEquatable<PaperId>
{
    // The text is _name followed by _suffix. The last piece is kept apart, because joining the two takes a lookup
    // that most IDs never need.
    private string? _name;
    private string? _suffix;

    // Hash of the whole text, however it is split up.
    private ulong _hash;

    /// <summary>Starts an interpolated ID. Called by the compiler.</summary>
    public PaperId(int literalLength, int formattedCount)
    {
        _name = "";
        _suffix = null;
        _hash = 0;
    }

    private PaperId(string? name)
    {
        _name = name;
        _suffix = null;
        _hash = Hash(0, name.AsSpan());
    }

    /// <summary>The text of the ID, or empty for a default ID.</summary>
    public readonly string Name => _suffix is null ? _name ?? "" : NameCache.Concat(_name!, _suffix.AsSpan(), _hash);

    /// <summary>Whether this is a default ID, which can't be given to an element.</summary>
    public readonly bool IsDefault => _name is null;

    public static implicit operator PaperId(string? name) => new(name);

    /// <summary>Adds a suffix to an ID, without allocating once the same name has been used recently.</summary>
    public static PaperId operator +(PaperId id, string? suffix)
    {
        id.Append(suffix);
        return id;
    }

    public static bool operator ==(PaperId left, PaperId right) => left.Equals(right);
    public static bool operator !=(PaperId left, PaperId right) => !left.Equals(right);

    public readonly bool Equals(PaperId other)
        => _hash == other._hash && IsDefault == other.IsDefault && string.Equals(Name, other.Name, StringComparison.Ordinal);

    public override readonly bool Equals(object? obj) => obj is PaperId other && Equals(other);
    public override readonly int GetHashCode() => Fold(_hash);
    public override readonly string ToString() => Name;

    #region Interpolation

    public void AppendLiteral(string value) => Append(value);

    public void AppendFormatted(string? value) => Append(value);

    public void AppendFormatted(PaperId value)
    {
        if (value.IsDefault) return;

        if (_name is null or "") this = value;
        else Append(value.Name);
    }

    public void AppendFormatted(ReadOnlySpan<char> value) => Append(value, null);

    public void AppendFormatted(int value)
    {
        Span<char> buffer = stackalloc char[16];
        value.TryFormat(buffer, out int length, default, CultureInfo.InvariantCulture);
        Append(buffer[..length], null);
    }

    public void AppendFormatted<T>(T value) => AppendFormatted(value, null);

    public void AppendFormatted<T>(T value, string? format)
    {
#if NET6_0_OR_GREATER
        // The runtime's own handler formats value types without boxing them, even when Paper is a debug build.
        Span<char> buffer = stackalloc char[128];
        var handler = new MemoryExtensions.TryWriteInterpolatedStringHandler(0, 1, buffer, CultureInfo.InvariantCulture, out _);
        handler.AppendFormatted(value, format);
        if (buffer.TryWrite(CultureInfo.InvariantCulture, ref handler, out int length))
        {
            Append(buffer[..length], null);
            return;
        }
#endif
        Append(Format(value, format));
    }

    public void AppendFormatted<T>(T value, int alignment, string? format = null)
    {
        string text = Format(value, format) ?? "";
        Append(alignment < 0 ? text.PadRight(-alignment) : text.PadLeft(alignment));
    }

    private static string? Format<T>(T value, string? format)
        => value is IFormattable formattable ? formattable.ToString(format, CultureInfo.InvariantCulture) : value?.ToString();

    #endregion

    private void Append(string? text) => Append(text.AsSpan(), text);

    // whole is the string that text spans, if there is one, so that it can be used as it is.
    private void Append(ReadOnlySpan<char> text, string? whole)
    {
        _name ??= "";
        if (text.IsEmpty) return;

        ulong hash = Hash(_hash, text);
        if (_name.Length == 0 && whole != null)
        {
            _name = whole;
        }
        else
        {
            _name = Name;
            _suffix = whole;
            if (whole == null) _name = NameCache.Concat(_name, text, hash);
        }

        _hash = hash;
    }

    /// <summary>
    /// Continues a hash with more text. The result is the same however the text is split up. Each character is a
    /// digit of a number in base P, so four can be worked out at once.
    /// </summary>
    private static ulong Hash(ulong hash, ReadOnlySpan<char> text)
    {
        const ulong P = 0x9E3779B97F4A7C15;
        const ulong P2 = unchecked(P * P);
        const ulong P3 = unchecked(P2 * P);
        const ulong P4 = unchecked(P3 * P);

        unchecked
        {
            while (text.Length >= 4)
            {
                hash = hash * P4 + (text[0] + 1ul) * P3 + (text[1] + 1ul) * P2 + (text[2] + 1ul) * P + (text[3] + 1ul);
                text = text[4..];
            }

            foreach (char c in text)
                hash = hash * P + (c + 1ul);
            return hash;
        }
    }

    // Mixes the high bits into the low ones, which on their own only depend on the low bits of the characters.
    private static int Fold(ulong hash)
    {
        unchecked
        {
            hash = (hash ^ (hash >> 32)) * 0xD6E8FEB86659FD93;
            return (int)(hash ^ (hash >> 32));
        }
    }

    /// <summary>
    /// The names most recently put together on this thread. It grows to fit the names in use, but only up to a
    /// limit, so IDs that are never used again don't pile up. A name that has dropped out only costs a new string.
    /// </summary>
    private static class NameCache
    {
        // Names are kept in sets picked by hash, newest first. The number of sets is a power of two.
        private const int SetSize = 8;
        private const int InitialSets = 512;
        private const int MaxSets = 8192;

        [ThreadStatic] private static Entry[]? s_names;

        private struct Entry
        {
            public ulong Hash;
            public string? Name;
        }

        /// <summary>Joins two strings. The hash is that of the result.</summary>
        public static string Concat(string prefix, ReadOnlySpan<char> suffix, ulong hash)
        {
            Entry[] names = s_names ??= new Entry[InitialSets * SetSize];
            foreach (ref readonly Entry entry in SetOf(names, hash))
            {
                if (entry.Name is not string name) break;
                if (entry.Hash == hash
                    && name.Length == prefix.Length + suffix.Length
                    && name.AsSpan(prefix.Length).SequenceEqual(suffix)
                    && name.AsSpan(0, prefix.Length).SequenceEqual(prefix.AsSpan()))
                    return name;
            }

            if (SetOf(names, hash)[SetSize - 1].Name != null && names.Length < MaxSets * SetSize)
                names = s_names = Grow(names);

            string added = string.Concat(prefix.AsSpan(), suffix);
            Add(names, new Entry { Hash = hash, Name = added });
            return added;
        }

        private static Span<Entry> SetOf(Entry[] names, ulong hash)
        {
            int sets = names.Length / SetSize;
            return names.AsSpan((Fold(hash) & (sets - 1)) * SetSize, SetSize);
        }

        // Drops the oldest name of the set if it is full.
        private static void Add(Entry[] names, Entry entry)
        {
            Span<Entry> set = SetOf(names, entry.Hash);
            set[..(SetSize - 1)].CopyTo(set[1..]);
            set[0] = entry;
        }

        private static Entry[] Grow(Entry[] names)
        {
            Entry[] larger = new Entry[names.Length * 2];
            // Backwards, so that the newest names of a set are again first.
            for (int i = names.Length - 1; i >= 0; i--)
            {
                if (names[i].Name != null) Add(larger, names[i]);
            }

            return larger;
        }
    }
}
