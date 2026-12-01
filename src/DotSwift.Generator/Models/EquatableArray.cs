using System.Collections;
using System.Collections.Immutable;

namespace DotSwift.Generator.Models;

/// <summary>
/// Value-equatable wrapper around <see cref="ImmutableArray{T}"/> for Roslyn incremental generator caching.
/// Unlike <see cref="ImmutableArray{T}"/>, which uses reference equality for its backing array,
/// <see cref="EquatableArray{T}"/> compares elements structurally so Roslyn can detect unchanged pipeline outputs.
/// </summary>
/// <typeparam name="T">The element type, which must implement <see cref="IEquatable{T}"/>.</typeparam>
internal readonly struct EquatableArray<T> : IEquatable<EquatableArray<T>>, IEnumerable<T>
    where T : IEquatable<T>
{
    /// <summary>Gets an empty <see cref="EquatableArray{T}"/> instance.</summary>
    public static readonly EquatableArray<T> Empty = new(ImmutableArray<T>.Empty);

    private readonly ImmutableArray<T> _array;

    /// <summary>
    /// Initializes a new instance of the <see cref="EquatableArray{T}"/> struct wrapping <paramref name="array"/>.
    /// </summary>
    /// <param name="array">The underlying immutable array (default arrays are treated as empty).</param>
    public EquatableArray(ImmutableArray<T> array)
    {
        _array = array;
    }

    /// <summary>Gets the number of elements contained in the array.</summary>
    public int Length => _array.IsDefault ? 0 : _array.Length;

    /// <summary>Gets a value indicating whether the array contains zero elements.</summary>
    public bool IsEmpty => _array.IsDefaultOrEmpty;

    /// <summary>Gets the element at the specified zero-based <paramref name="index"/>.</summary>
    /// <param name="index">The zero-based index of the element to retrieve.</param>
    public T this[int index] => AsImmutableArray()[index];

    /// <summary>
    /// Returns the underlying <see cref="ImmutableArray{T}"/>, normalizing default instances to <see cref="ImmutableArray{T}.Empty"/>.
    /// </summary>
    /// <returns>A non-default <see cref="ImmutableArray{T}"/>.</returns>
    public ImmutableArray<T> AsImmutableArray()
        => _array.IsDefault ? ImmutableArray<T>.Empty : _array;

    /// <inheritdoc />
    public bool Equals(EquatableArray<T> other)
    {
        var left = AsImmutableArray();
        var right = other.AsImmutableArray();

        if (left.Length != right.Length)
        {
            return false;
        }

        for (int i = 0; i < left.Length; i++)
        {
            if (!EqualityComparer<T>.Default.Equals(left[i], right[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc />
    public override bool Equals(object? obj)
        => obj is EquatableArray<T> other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var array = AsImmutableArray();
        unchecked
        {
            int hash = array.Length;
            for (int i = 0; i < array.Length; i++)
            {
                T item = array[i];
                hash = (hash * 397) ^ (item is null ? 0 : EqualityComparer<T>.Default.GetHashCode(item));
            }
            return hash;
        }
    }

    /// <summary>Determines whether two <see cref="EquatableArray{T}"/> instances are structurally equal.</summary>
    public static bool operator ==(EquatableArray<T> left, EquatableArray<T> right) => left.Equals(right);

    /// <summary>Determines whether two <see cref="EquatableArray{T}"/> instances are not structurally equal.</summary>
    public static bool operator !=(EquatableArray<T> left, EquatableArray<T> right) => !left.Equals(right);

    /// <summary>Returns a struct enumerator over the underlying <see cref="ImmutableArray{T}"/>.</summary>
    public ImmutableArray<T>.Enumerator GetEnumerator() => AsImmutableArray().GetEnumerator();

    /// <inheritdoc />
    IEnumerator<T> IEnumerable<T>.GetEnumerator() => ((IEnumerable<T>)AsImmutableArray()).GetEnumerator();

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable)AsImmutableArray()).GetEnumerator();

    /// <summary>Implicitly wraps an <see cref="ImmutableArray{T}"/> as an <see cref="EquatableArray{T}"/>.</summary>
    public static implicit operator EquatableArray<T>(ImmutableArray<T> array) => new(array);
}

/// <summary>
/// Convenience extension methods for constructing <see cref="EquatableArray{T}"/> instances.
/// </summary>
internal static class EquatableArrayExtensions
{
    /// <summary>Wraps an <see cref="ImmutableArray{T}"/> in an <see cref="EquatableArray{T}"/>.</summary>
    public static EquatableArray<T> ToEquatableArray<T>(this ImmutableArray<T> array)
        where T : IEquatable<T>
        => new(array);

    /// <summary>Materializes an <see cref="IEnumerable{T}"/> into an <see cref="EquatableArray{T}"/>.</summary>
    public static EquatableArray<T> ToEquatableArray<T>(this IEnumerable<T> source)
        where T : IEquatable<T>
        => new(source.ToImmutableArray());
}
