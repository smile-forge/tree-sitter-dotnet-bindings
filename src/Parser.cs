//
// .NET bindings for tree-sitter
// Copyright (c) 2025 Marius Greuel
// SPDX-License-Identifier: MIT
// https://github.com/mariusgreuel/tree-sitter-dotnet-bindings
//

using static TreeSitter.Native;
using System.Runtime.InteropServices;

namespace TreeSitter;

/// <summary>
/// Represents a parser that can build syntax trees from source code.
/// </summary>
public class Parser : IDisposable, IEquatable<Parser>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Parser"/> class.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the parser cannot be created.</exception>
    public Parser()
    {
        PreloadTreesitterLibrary();

        _self = ts_parser_new();
        if (_self == IntPtr.Zero)
        {
            throw new InvalidOperationException("Failed to create a new parser instance.");
        }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Parser"/> class.
    /// </summary>
    /// <param name="language">The language used for parsing.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="language"/> is <see langword="null"/>.</exception>
    public Parser(Language language) : this()
    {
        Language = language ?? throw new ArgumentNullException(nameof(language), "Language cannot be null.");
    }

    /// <summary>
    /// Finalizes the object.
    /// </summary>
    ~Parser() => Dispose(false);

    internal IntPtr Self => _isDisposed == 0 ? _self : throw new ObjectDisposedException(GetType().FullName);

    /// <summary>
    /// Sets the parser's current logger.
    /// </summary>
    public Logger? Logger
    {
        get => _logger;
        set
        {
            _logger = value;

            if (_logger != null)
            {
                var tsLogger = new TSLogger
                {
                    payload = IntPtr.Zero,
                    log = (payload, logType, message) => _logger(logType, message)
                };
                ts_parser_set_logger(Self, tsLogger);
            }
        }
    }

    /// <summary>
    /// Gets or sets the parser's current language.
    /// </summary>
    public Language? Language
    {
        get
        {
            var language = ts_parser_language(Self);
            return language != IntPtr.Zero ? new Language(language) : null;
        }

        set
        {
            if (!ts_parser_set_language(Self, value != null ? value.Self : IntPtr.Zero))
            {
                throw new InvalidOperationException("The language version is incompatible with this library.");
            }
        }
    }

    /// <summary>
    /// Gets or sets the ranges of text that the parser should include when parsing.
    /// </summary>
    public IReadOnlyList<Range> IncludedRanges
    {
        get => new RangeCollection(ts_parser_included_ranges(Self, out var count), count, false);
        set
        {
            if (value == null)
            {
                throw new ArgumentNullException(nameof(value), "Included ranges cannot be null.");
            }

            var ranges = value.Select(range => range._self).ToArray();
            if (!ts_parser_set_included_ranges(Self, ranges, (uint)ranges.Length))
            {
                throw new InvalidOperationException("The given ranges must be ordered from earliest to latest in the document, and they must not overlap.");
            }
        }
    }

    /// <summary>
    /// Parse some source code and create a syntax tree.
    /// </summary>
    /// <param name="source">The source code.</param>
    /// <returns>The syntax tree.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="source"/> is <see langword="null"/>.</exception>
    public Tree? Parse(string source)
    {
        if (source == null)
        {
            throw new ArgumentNullException(nameof(source), "Source code cannot be null.");
        }

        return Parse(source, null);
    }

    /// <summary>
    /// Parse some source code and update the previous syntax tree.
    /// </summary>
    /// <param name="source">The source code.</param>
    /// <param name="oldTree">The previous syntax tree.</param>
    /// <returns>The syntax tree.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="source"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// If you are parsing the document for the first time, pass <see langword="null"/> for
    /// <paramref name="oldTree"/>. Otherwise, if you have already parsed an earlier
    /// version of this document and the document has since been edited, pass the
    /// previous syntax tree so that the unchanged parts of it can be reused.
    /// This will save time and memory. For this to work correctly, you must have
    /// already edited the old syntax tree using the <see cref="Tree.Edit"/> function in a
    /// way that exactly matches the source code changes.
    /// </remarks>
    public Tree? Parse(string source, Tree? oldTree)
    {
        if (source == null)
        {
            throw new ArgumentNullException(nameof(source), "Source code cannot be null.");
        }

        var oldTreePtr = oldTree?.Self ?? IntPtr.Zero;
        var tree = ts_parser_parse_string_encoding(Self, oldTreePtr, source, (uint)source.Length * 2, InputEncoding.UTF16LE);
        return tree != IntPtr.Zero ? new Tree(tree, TextSource.Of(source)) : null;
    }

    /// <summary>
    /// Parse source code read a stretch at a time from <paramref name="source"/>, and update the previous syntax tree — without the
    /// source ever being copied into one string.
    /// </summary>
    /// <param name="source">The source code.</param>
    /// <param name="oldTree">The previous syntax tree.</param>
    /// <returns>The syntax tree, which reads the text of its nodes from <paramref name="source"/>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="source"/> is <see langword="null"/>.</exception>
    /// <remarks>See <see cref="Parse(string, Tree?)"/> for how <paramref name="oldTree"/> is reused.</remarks>
    public Tree? Parse(TextSource source, Tree? oldTree)
    {
        if (source == null)
        {
            throw new ArgumentNullException(nameof(source), "Source code cannot be null.");
        }

        if (source is StringTextSource text)
        {
            return Parse(text.Text, oldTree);
        }

        using var reader = new SourceReader(source);
        var input = new TSInput { payload = IntPtr.Zero, read = reader.Callback, encoding = InputEncoding.UTF16LE, decode = IntPtr.Zero };
        var tree = ts_parser_parse(Self, oldTree?.Self ?? IntPtr.Zero, input);

        return tree != IntPtr.Zero ? new Tree(tree, source) : null;
    }

    /// <summary>Hands the parser the source a stretch at a time, from a buffer pinned for the length of one parse.</summary>
    sealed class SourceReader : IDisposable
    {
        const int Stretch = 16 * 1024;

        readonly TextSource _source;
        readonly char[] _buffer = new char[Stretch];
        readonly TSReadCallback _read;
        GCHandle _pinned;

        internal SourceReader(TextSource source)
        {
            _source = source;
            _pinned = GCHandle.Alloc(_buffer, GCHandleType.Pinned);
            _read = Read;
            Callback = Marshal.GetFunctionPointerForDelegate(_read);
        }

        internal IntPtr Callback { get; }

        IntPtr Read(IntPtr payload, uint byteIndex, TSPoint position, out uint bytesRead)
        {
            var at = (int)(byteIndex / 2);
            var count = at < _source.Length ? _source.Read(at, _buffer, _buffer.Length) : 0;

            bytesRead = (uint)(count * 2);
            return _pinned.AddrOfPinnedObject();
        }

        public void Dispose()
        {
            _pinned.Free();
            GC.KeepAlive(_read);
        }
    }

    /// <summary>
    /// Instruct the parser to start the next parse from the beginning.
    /// </summary>
    public void Reset()
    {
        ts_parser_reset(Self);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Disposes the object.
    /// </summary>
    /// <param name="disposing">Set to <see langword="true"/> to dispose managed resources.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (Interlocked.CompareExchange(ref _isDisposed, 1, 0) == 0)
        {
            ts_parser_delete(_self);
        }
    }

    /// <inheritdoc/>
    public override bool Equals(object? other)
    {
        return other is Parser parser && Equals(parser);
    }

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        return Self.GetHashCode();
    }

    /// <inheritdoc/>
    public bool Equals(Parser? other)
    {
        return other is not null && Self == other.Self;
    }

    readonly IntPtr _self;
    int _isDisposed;
    Logger? _logger;
}
