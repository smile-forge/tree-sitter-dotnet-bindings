//
// .NET bindings for tree-sitter
// Copyright (c) 2025 Marius Greuel
// SPDX-License-Identifier: MIT
// https://github.com/mariusgreuel/tree-sitter-dotnet-bindings
//

namespace TreeSitter;

/// <summary>
/// Source code a parser reads a stretch at a time, rather than all at once as one string — so a document held as anything but one string
/// (a rope, a memory-mapped file) is parsed without first being copied into one.
/// </summary>
public abstract class TextSource
{
    /// <summary>Gets how many UTF-16 characters the source holds.</summary>
    public abstract int Length { get; }

    /// <summary>
    /// Copies up to <paramref name="count"/> characters from <paramref name="start"/> into the start of <paramref name="buffer"/>, and
    /// returns how many it copied: at least one, unless <paramref name="start"/> is the end of the source — a source held in pieces may
    /// stop at the end of the piece <paramref name="start"/> is in.
    /// </summary>
    /// <param name="start">The index of the first character to copy.</param>
    /// <param name="buffer">The buffer to copy into.</param>
    /// <param name="count">How many characters to copy at most.</param>
    /// <returns>The number of characters copied.</returns>
    public abstract int Read(int start, char[] buffer, int count);

    /// <summary>Gets the character at <paramref name="index"/>.</summary>
    /// <param name="index">The index of the character.</param>
    public virtual char this[int index]
    {
        get
        {
            var one = new char[1];
            return Read(index, one, 1) == 1 ? one[0] : throw new ArgumentOutOfRangeException(nameof(index));
        }
    }

    /// <summary>Gets the characters from <paramref name="startIndex"/> to <paramref name="endIndex"/> as a string.</summary>
    /// <param name="startIndex">The start of the range.</param>
    /// <param name="endIndex">The end of the range.</param>
    /// <returns>The string content.</returns>
    public virtual string GetText(int startIndex, int endIndex)
    {
        if (startIndex < 0 || endIndex < startIndex || endIndex > Length)
        {
            throw new ArgumentOutOfRangeException(nameof(endIndex));
        }

        var builder = new System.Text.StringBuilder(endIndex - startIndex);
        var buffer = new char[Math.Min(endIndex - startIndex, 4096)];

        for (var at = startIndex; at < endIndex;)
        {
            var read = Read(at, buffer, Math.Min(buffer.Length, endIndex - at));
            if (read <= 0) break;

            builder.Append(buffer, 0, read);
            at += read;
        }

        return builder.ToString();
    }

    /// <summary>Source code held as one string.</summary>
    /// <param name="text">The source code.</param>
    /// <returns>A source that reads <paramref name="text"/>.</returns>
    public static TextSource Of(string text) => new StringTextSource(text ?? throw new ArgumentNullException(nameof(text)));
}

/// <summary>Source code held as one string.</summary>
internal sealed class StringTextSource : TextSource
{
    internal StringTextSource(string text) => Text = text;

    /// <summary>Gets the string the source reads.</summary>
    public string Text { get; }

    /// <inheritdoc/>
    public override int Length => Text.Length;

    /// <inheritdoc/>
    public override char this[int index] => Text[index];

    /// <inheritdoc/>
    public override int Read(int start, char[] buffer, int count)
    {
        var copied = Math.Max(0, Math.Min(count, Text.Length - start));
        Text.CopyTo(start, buffer, 0, copied);
        return copied;
    }

    /// <inheritdoc/>
    public override string GetText(int startIndex, int endIndex) => Text.Substring(startIndex, endIndex - startIndex);
}
