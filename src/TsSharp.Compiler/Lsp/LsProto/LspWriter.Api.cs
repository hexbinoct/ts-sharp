// What the messages of the API need beyond those of the language server.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Buffers.Text;
using System.IO;
using TsSharp.Api.Encoder;

namespace TsSharp.Lsp.LsProto;

public sealed partial class LspWriter
{
    /// <summary>The number of bytes so far.</summary>
    public int Length => _length;

    /// <summary>What was written, for as long as nothing more is.</summary>
    public ReadOnlyMemory<byte> WrittenMemory => _buffer.AsMemory(0, _length);

    /// <summary>Takes back everything from <paramref name="length"/> on.</summary>
    public void Truncate(int length) => _length = length;

    public void BeginArray() => Byte((byte)'[');

    /// <summary>What goes before each item of an array.</summary>
    public void Item() => Element((byte)'[');

    public void EndArray() => Byte((byte)']');

    public void UInt64(ulong value)
    {
        Utf8Formatter.TryFormat(value, Reserve(20), out int length);
        _length += length;
    }

    /// <summary>
    /// Takes back the property that was written from <paramref name="start"/> on if its value has nothing in it: Go's
    /// <c>omitempty</c>, which looks at the JSON.
    /// </summary>
    public void RemoveIfEmpty(int start)
    {
        ReadOnlySpan<byte> property = _buffer.AsSpan(start.._length);
        property = property[(property.IndexOf((byte)':') + 1)..];
        if (property is [_, _] ? property is [(byte)'{', _] or [(byte)'[', _] or [(byte)'"', _] : property.SequenceEqual("null"u8))
        {
            _length = start;
        }
    }

    /// <summary>A node handle: <c>"index.kind.#file.path"</c>.</summary>
    public void NodeHandle(uint index, uint kind, ulong file, string path)
    {
        Byte((byte)'"');
        Integer(index);
        Byte((byte)'.');
        Integer(kind);
        Raw(".#"u8);
        UInt64(file);
        int dot = _length;
        String(path);
        _buffer[dot] = (byte)'.'; // where the path's own quote was
    }

    /// <summary>The bytes of a syntax tree as a string in base64.</summary>
    public void Base64(EncodedTree tree)
    {
        Reserve(checked((int)((tree.Length + 2) / 3 * 4) + 2));
        Byte((byte)'"');
        var stream = new Base64Stream(this);
        tree.WriteTo(stream);
        stream.Finish();
        Byte((byte)'"');
    }

    public void Base64(ReadOnlySpan<byte> bytes)
    {
        System.Buffers.Text.Base64.EncodeToUtf8(bytes, Reserve(System.Buffers.Text.Base64.GetMaxEncodedToUtf8Length(bytes.Length)), out _, out int written);
        _length += written;
    }

    /// <summary>Takes the bytes in pieces of any length and gives them on in groups of three.</summary>
    private sealed class Base64Stream(LspWriter writer) : Stream
    {
        private readonly byte[] _group = new byte[3];
        private int _count; // in it

        public override void Write(ReadOnlySpan<byte> bytes)
        {
            while (_count != 0 && bytes.Length != 0)
            {
                _group[_count++] = bytes[0];
                bytes = bytes[1..];
                if (_count == 3)
                {
                    Finish();
                }
            }
            int whole = bytes.Length / 3 * 3;
            if (whole != 0)
            {
                writer.Base64(bytes[..whole]);
            }
            bytes = bytes[whole..];
            if (bytes.Length != 0)
            {
                bytes.CopyTo(_group);
                _count = bytes.Length;
            }
        }

        public void Finish()
        {
            writer.Base64(_group.AsSpan(0, _count));
            _count = 0;
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Flush()
        {
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
