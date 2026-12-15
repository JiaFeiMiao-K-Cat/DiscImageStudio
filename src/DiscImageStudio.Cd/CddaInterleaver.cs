// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2008-2022 arduinocelentano
// Copyright (c) 2026 Disc Image Studio contributors
// Adapted from CDImage's converter.cpp / converter.h:
// https://github.com/arduinocelentano/cdimage/tree/de5ca19f403b86934cfedb6793ca75f6716080c0/src
// C# port and subsequent stream, byte-order and shared-table changes: 2026.
// Attribution restored 2026-10-25; see Git history and THIRD-PARTY-NOTICES.txt.

using System.IO;

namespace DiscImageStudio.Cd;

internal sealed class CddaInterleaver(CdAudioByteOrder audioByteOrder)
{
    private const int SectorBytes = CdDiscParameters.BytesPerSector;
    private const int FrameBytes = CddaInterleaveTable.BytesPerFrame;
    private static readonly ushort[] BigEndianOffsets = BuildOffsets(0);
    private static readonly ushort[] LittleEndianOffsets = BuildOffsets(1);
    private readonly ushort[] _offsets = audioByteOrder == CdAudioByteOrder.LittleEndian
        ? LittleEndianOffsets : BigEndianOffsets;
    private readonly byte[] _window = new byte[SectorBytes + CddaInterleaveTable.FramesPerCycle * FrameBytes];
    private int _position;

    private static ushort[] BuildOffsets(int byteSwapMask)
    {
        var offsets = new ushort[SectorBytes];
        for (int i = 0; i < offsets.Length; i++)
        {
            // Swap the bytes of each 16-bit sample after applying the CIRC delay.
            int destination = i + CddaInterleaveTable.FileOffsetFor(i % FrameBytes);
            offsets[i] = checked((ushort)(destination ^ byteSwapMask));
        }
        return offsets;
    }

    internal void Add(byte value, Stream output)
    {
        _window[_offsets[_position++]] = value;
        if (_position == SectorBytes) Emit(output, SectorBytes);
    }

    internal void Add(ReadOnlySpan<byte> values, Stream output)
    {
        while (!values.IsEmpty)
        {
            int count = Math.Min(values.Length, SectorBytes - _position);
            ReadOnlySpan<ushort> offsets = _offsets.AsSpan(_position, count);
            for (int i = 0; i < offsets.Length; i++)
                _window[offsets[i]] = values[i];
            _position += count;
            values = values[count..];
            if (_position == SectorBytes) Emit(output, SectorBytes);
        }
    }

    internal void Flush(Stream output)
    {
        int completeBytes = _position - _position % FrameBytes;
        if (completeBytes > 0) Emit(output, completeBytes);
    }

    private void Emit(Stream output, int completeBytes)
    {
        if (completeBytes == SectorBytes)
        {
            output.Write(_window.AsSpan(0, SectorBytes));
        }
        else
        {
            // Pad only the copy. Delayed bytes and any unfinished input frame
            // must survive a partial flush followed by more input.
            var padded = new byte[SectorBytes];
            _window.AsSpan(0, completeBytes).CopyTo(padded);
            output.Write(padded);
        }

        // Each column has one source per frame. Moving by whole frames preserves
        // the offsets, and future input overwrites the vacated tail before use.
        _window.AsSpan(completeBytes).CopyTo(_window);
        _position -= completeBytes;
    }
}
