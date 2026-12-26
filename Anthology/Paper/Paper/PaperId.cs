// This file is part of the Prowl Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Prowl.PaperUI;

/// <summary>
/// Identifies an element among its siblings. Converts from a string, and an interpolated string such as
/// <c>$"{id}_row_{i}"</c> passed as a PaperId builds its name without allocating, once the same name has been
/// used recently on the same thread.
/// </summary>
[InterpolatedStringHandler]
public struct PaperId : IEquatable<PaperId>
{
    private string? _name;

    // Hash of the characters of _name, so appending doesn't have to read them again. Zero until it is needed.
    private uint _hash;

    /// <summary>Starts an interpolated ID. Called by the compiler.</summary>
    public PaperId(int literalLength, int formattedCount)
    {
        _name = "";
        _hash = 0;
    }

    private PaperId(string? name)
    {
        _name = name;
        _hash = 0;
    }

    /// <summary>The text of the ID, or empty for a default ID.</summary>
    public readonly string Name => _name ?? "";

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

    public readonly bool Equals(PaperId other) => string.Equals(_name, other._name, StringComparison.Ordinal);
    public override readonly bool Equals(object? obj) => obj is PaperId other && Equals(other);
    public override readonly int GetHashCode() => _name?.GetHashCode() ?? 0;
    public override readonly string ToString() => Name;

    #region Interpolation

    public void AppendLiteral(string value) => Append(value);

    public void AppendFormatted(string? value) => Append(value);

    public void AppendFormatted(PaperId value) => Append(value._name);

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

        if (_name.Length == 0 && whole != null)
        {
            _name = whole;
            _hash = 0;
            return;
        }

        if (_hash == 0) _hash = NameCache.Hash(NameCache.EmptyHash, _name.AsSpan());
        _hash = NameCache.Hash(_hash, text);
        _name = NameCache.Concat(_name, text, _hash);
    }

    /// <summary>
    /// The names most recently put together on this thread. It grows to fit the names in use, but only up to a
    /// limit, so IDs that are never used again don't pile up. A name that has dropped out only costs a new string.
    /// </summary>
    private static class NameCache
    {
        public const uint EmptyHash = 2166136261;

        // Names are kept in sets picked by hash, newest first. The number of sets is a power of two.
        private const int SetSize = 8;
        private const int InitialSets = 512;
        private const int MaxSets = 8192;

        [ThreadStatic] private static string?[]? s_names;

        // FNV-1a.
        public static uint Hash(uint hash, ReadOnlySpan<char> text)
        {
            foreach (char c in text)
                hash = (hash ^ c) * 16777619;
            return hash;
        }

        /// <summary>Joins two strings. The hash is that of the result.</summary>
        public static string Concat(string prefix, ReadOnlySpan<char> suffix, uint hash)
        {
            string?[] names = s_names ??= new string?[InitialSets * SetSize];
            foreach (string? name in SetOf(names, hash))
            {
                if (name == null) break;
                if (name.Length == prefix.Length + suffix.Length
                    && name.AsSpan(prefix.Length).SequenceEqual(suffix)
                    && name.AsSpan(0, prefix.Length).SequenceEqual(prefix.AsSpan()))
                    return name;
            }

            if (SetOf(names, hash)[SetSize - 1] != null && names.Length < MaxSets * SetSize)
                names = s_names = Grow(names);

            string added = string.Concat(prefix.AsSpan(), suffix);
            Add(names, added, hash);
            return added;
        }

        private static Span<string?> SetOf(string?[] names, uint hash)
        {
            int sets = names.Length / SetSize;
            return names.AsSpan((int)((hash ^ (hash >> 16)) & (uint)(sets - 1)) * SetSize, SetSize);
        }

        // Drops the oldest name of the set if it is full.
        private static void Add(string?[] names, string name, uint hash)
        {
            Span<string?> set = SetOf(names, hash);
            set[..(SetSize - 1)].CopyTo(set[1..]);
            set[0] = name;
        }

        private static string?[] Grow(string?[] names)
        {
            string?[] larger = new string?[names.Length * 2];
            // Backwards, so that the newest names of a set are again first.
            for (int i = names.Length - 1; i >= 0; i--)
            {
                if (names[i] is string name)
                    Add(larger, name, Hash(EmptyHash, name.AsSpan()));
            }

            return larger;
        }
    }
}
