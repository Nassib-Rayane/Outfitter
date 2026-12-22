using System.Numerics;
using System.Runtime.InteropServices;

namespace Outfitter.Core.Simulation;

/// <summary>A set of NPC variants, by index.</summary>
public sealed class BitSet
{
    private readonly ulong[] _words;

    public int Size { get; }

    public BitSet(int size, bool full = false)
    {
        Size = size;
        _words = new ulong[(size + 63) / 64];
        if (!full) return;
        Array.Fill(_words, ulong.MaxValue);
        if (size % 64 != 0) _words[^1] = (1UL << (size % 64)) - 1;
    }

    private BitSet(BitSet other)
    {
        Size = other.Size;
        _words = (ulong[])other._words.Clone();
    }

    public BitSet Clone() => new(this);

    public bool this[int index]
    {
        get => (_words[index >> 6] >> index & 1) != 0;
        set
        {
            if (value) _words[index >> 6] |= 1UL << index;
            else _words[index >> 6] &= ~(1UL << index);
        }
    }

    public BitSet And(BitSet other)
    {
        Combine(other, (a, b) => a & b, (a, b) => a & b);
        return this;
    }

    public BitSet Or(BitSet other)
    {
        Combine(other, (a, b) => a | b, (a, b) => a | b);
        return this;
    }

    public BitSet AndNot(BitSet other)
    {
        Combine(other, (a, b) => a & ~b, (a, b) => a & ~b);
        return this;
    }

    private void Combine(BitSet other, Func<Vector<ulong>, Vector<ulong>, Vector<ulong>> wide, Func<ulong, ulong, ulong> narrow)
    {
        var a = MemoryMarshal.Cast<ulong, Vector<ulong>>(_words.AsSpan());
        var b = MemoryMarshal.Cast<ulong, Vector<ulong>>(other._words.AsSpan());
        for (int i = 0; i < a.Length; i++) a[i] = wide(a[i], b[i]);
        for (int i = a.Length * Vector<ulong>.Count; i < _words.Length; i++) _words[i] = narrow(_words[i], other._words[i]);
    }

    public bool Any() => _words.AsSpan().ContainsAnyExcept(0UL);

    public int Count()
    {
        int count = 0;
        foreach (ulong word in _words) count += BitOperations.PopCount(word);
        return count;
    }

    public IEnumerable<int> Indices()
    {
        for (int i = 0; i < _words.Length; i++)
        {
            for (ulong word = _words[i]; word != 0; word &= word - 1) yield return (i << 6) + BitOperations.TrailingZeroCount(word);
        }
    }
}
