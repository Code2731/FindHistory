using System.Buffers.Binary;
using System.Text;

namespace FindHistory.JumpListProbe;

/// <summary>
/// Minimal read-only reader for the OLE Compound File Binary (CFB) container.
/// It supports the structures used by automatic Jump List files: FAT, mini FAT,
/// directory entries and the root mini stream.
/// </summary>
public sealed class CompoundFile
{
    private static readonly byte[] Signature = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
    private const int HeaderLength = 512;
    private const uint EndOfChain = 0xFFFFFFFE;
    private const uint FreeSector = 0xFFFFFFFF;

    private readonly byte[] _data;
    private readonly int _sectorSize;
    private readonly int _miniSectorSize;
    private readonly uint _miniStreamCutoff;
    private readonly uint[] _fat;
    private readonly uint[] _miniFat;
    private readonly byte[] _miniStream;
    private readonly Dictionary<string, DirectoryEntry> _streams;

    private CompoundFile(byte[] data)
    {
        _data = data;
        if (data.Length < HeaderLength) throw new InvalidDataException("CFB file is smaller than its header.");

        var header = data.AsSpan(0, HeaderLength);
        if (!header[..8].SequenceEqual(Signature)) throw new InvalidDataException("Not a compound file.");
        ushort majorVersion = BinaryPrimitives.ReadUInt16LittleEndian(header[26..]);
        if (majorVersion is not (3 or 4)) throw new InvalidDataException($"Unsupported CFB major version {majorVersion}.");
        ushort sectorShift = BinaryPrimitives.ReadUInt16LittleEndian(header[30..]);
        if (sectorShift is not (9 or 12)) throw new InvalidDataException($"Unsupported CFB sector shift {sectorShift}.");
        ushort miniSectorShift = BinaryPrimitives.ReadUInt16LittleEndian(header[32..]);
        if (miniSectorShift != 6) throw new InvalidDataException($"Unsupported CFB mini sector shift {miniSectorShift}.");
        if (BinaryPrimitives.ReadUInt16LittleEndian(header[28..]) != 0xFFFE)
            throw new InvalidDataException("Unsupported CFB byte order.");

        _sectorSize = 1 << sectorShift;
        _miniSectorSize = 1 << miniSectorShift;
        _miniStreamCutoff = BinaryPrimitives.ReadUInt32LittleEndian(header[56..]);
        if (_miniStreamCutoff == 0) _miniStreamCutoff = 4096;

        uint fatSectorCount = BinaryPrimitives.ReadUInt32LittleEndian(header[44..]);
        uint firstDirectorySector = BinaryPrimitives.ReadUInt32LittleEndian(header[48..]);
        uint firstMiniFatSector = BinaryPrimitives.ReadUInt32LittleEndian(header[60..]);
        uint miniFatSectorCount = BinaryPrimitives.ReadUInt32LittleEndian(header[64..]);
        uint firstDifatSector = BinaryPrimitives.ReadUInt32LittleEndian(header[68..]);
        uint difatSectorCount = BinaryPrimitives.ReadUInt32LittleEndian(header[72..]);

        var fatSectorNumbers = new List<uint>();
        for (int i = 0; i < 109; i++)
        {
            uint sector = BinaryPrimitives.ReadUInt32LittleEndian(header[(76 + i * 4)..]);
            if (sector != FreeSector) fatSectorNumbers.Add(sector);
        }

        uint difatSector = firstDifatSector;
        int difatGuard = 0;
        for (uint i = 0; i < difatSectorCount && difatSector is not (EndOfChain or FreeSector); i++)
        {
            if (++difatGuard > 1_000_000) throw new InvalidDataException("DIFAT chain is too long.");
            var sector = GetSector(difatSector);
            int entriesPerSector = _sectorSize / 4;
            for (int j = 0; j < entriesPerSector - 1; j++)
            {
                uint fatSector = BinaryPrimitives.ReadUInt32LittleEndian(sector[(j * 4)..]);
                if (fatSector != FreeSector) fatSectorNumbers.Add(fatSector);
            }
            difatSector = BinaryPrimitives.ReadUInt32LittleEndian(sector[((entriesPerSector - 1) * 4)..]);
        }

        if (fatSectorCount != 0 && fatSectorNumbers.Count != fatSectorCount)
            throw new InvalidDataException($"CFB FAT sector count mismatch: header={fatSectorCount}, found={fatSectorNumbers.Count}.");

        var fat = new List<uint>(fatSectorNumbers.Count * (_sectorSize / 4));
        foreach (uint sectorNumber in fatSectorNumbers)
        {
            var sector = GetSector(sectorNumber);
            for (int i = 0; i < _sectorSize / 4; i++)
                fat.Add(BinaryPrimitives.ReadUInt32LittleEndian(sector[(i * 4)..]));
        }
        _fat = fat.ToArray();
        if (_fat.Length == 0) throw new InvalidDataException("CFB file has no FAT entries.");
        byte[] directoryBytes = ReadRegularChain(firstDirectorySector, null);
        var entries = ParseDirectory(directoryBytes);
        var root = entries.FirstOrDefault(e => e.ObjectType == 5)
            ?? throw new InvalidDataException("CFB root entry is missing.");
        _streams = entries.Where(e => e.ObjectType == 2 && e.Name.Length > 0)
            .GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        if (miniFatSectorCount > 0 && firstMiniFatSector is not (EndOfChain or FreeSector))
        {
            byte[] miniFatBytes = ReadRegularChain(firstMiniFatSector,
                checked((int)(miniFatSectorCount * (uint)_sectorSize)));
            _miniFat = new uint[miniFatBytes.Length / 4];
            for (int i = 0; i < _miniFat.Length; i++)
                _miniFat[i] = BinaryPrimitives.ReadUInt32LittleEndian(miniFatBytes.AsSpan(i * 4));
        }
        else
        {
            _miniFat = [];
        }

        if (root.Size > 0 && root.StartSector is not (EndOfChain or FreeSector))
        {
            if (root.Size > int.MaxValue) throw new InvalidDataException("CFB mini stream is too large.");
            _miniStream = ReadRegularChain(root.StartSector, (int)root.Size);
        }
        else
        {
            _miniStream = [];
        }
    }

    public static CompoundFile Open(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return new CompoundFile(memory.ToArray());
    }

    public static CompoundFile Open(byte[] data) => new(data);

    public IReadOnlyList<string> StreamNames => _streams.Keys.ToArray();

    public bool TryGetStream(string name, out byte[] data)
    {
        if (!_streams.TryGetValue(name, out var entry))
        {
            data = [];
            return false;
        }
        data = ReadStream(entry);
        return true;
    }

    public byte[] ReadStream(string name)
    {
        if (!_streams.TryGetValue(name, out var entry))
            throw new KeyNotFoundException($"Stream not found: {name}");
        return ReadStream(entry);
    }

    private byte[] ReadStream(DirectoryEntry entry)
    {
        if (entry.Size == 0) return [];
        if (entry.Size > int.MaxValue)
            throw new InvalidDataException($"Stream '{entry.Name}' is too large.");
        int size = (int)entry.Size;
        bool useMini = entry.Size < _miniStreamCutoff
            && _miniStream.Length > 0
            && entry.StartSector < _miniFat.Length;
        return useMini
            ? ReadMiniChain(entry.StartSector, size, entry.Name)
            : ReadRegularChain(entry.StartSector, size);
    }

    private ReadOnlySpan<byte> GetSector(uint sectorNumber)
    {
        long offset = ((long)sectorNumber + 1) * _sectorSize;
        if (offset < 0 || offset >= _data.Length)
            throw new InvalidDataException($"CFB sector {sectorNumber} is outside the file.");
        if (offset + _sectorSize <= _data.Length)
            return _data.AsSpan((int)offset, _sectorSize);

        // Some externally copied Jump List files end with a partially written sector.
        // Zero-pad the tail so read-only recovery can still use the intact entries.
        var padded = new byte[_sectorSize];
        int available = (int)(_data.Length - offset);
        _data.AsSpan((int)offset, available).CopyTo(padded);
        return padded;
    }
    private byte[] ReadRegularChain(uint startSector, int? size)
    {
        using var output = size.HasValue ? new MemoryStream(size.Value) : new MemoryStream();
        uint current = startSector;
        int guard = 0;
        int maxSectors = _data.Length / _sectorSize + 1;
        while (current != EndOfChain)
        {
            if (++guard > maxSectors) throw new InvalidDataException("CFB sector chain is too long.");
            if (current >= _fat.Length)
                throw new InvalidDataException($"CFB sector {current} is outside the FAT.");
            var sector = GetSector(current);
            if (size.HasValue)
            {
                int remaining = size.Value - (int)output.Length;
                if (remaining <= 0) break;
                output.Write(sector[..Math.Min(sector.Length, remaining)]);
            }
            else
            {
                output.Write(sector);
            }
            current = _fat[current];
        }
        if (size.HasValue && output.Length != size.Value)
            throw new InvalidDataException(
                $"CFB stream ended at {output.Length} bytes, expected {size.Value}.");
        return output.ToArray();
    }

    private byte[] ReadMiniChain(uint startSector, int size, string name)
    {
        var output = new byte[size];
        uint current = startSector;
        int written = 0;
        int guard = 0;
        int maxSectors = _miniStream.Length / _miniSectorSize + 1;
        while (written < size)
        {
            if (++guard > maxSectors)
                throw new InvalidDataException($"Mini sector chain for '{name}' is too long.");
            if (current >= _miniFat.Length)
                throw new InvalidDataException($"Mini sector {current} is outside the mini FAT.");
            long offset = (long)current * _miniSectorSize;
            if (offset < 0 || offset + _miniSectorSize > _miniStream.Length)
                throw new InvalidDataException($"Mini sector {current} is outside the mini stream.");
            int toCopy = Math.Min(_miniSectorSize, size - written);
            _miniStream.AsSpan((int)offset, toCopy).CopyTo(output.AsSpan(written));
            written += toCopy;
            current = _miniFat[current];
        }
        return output;
    }

    private static List<DirectoryEntry> ParseDirectory(byte[] directoryBytes)
    {
        var entries = new List<DirectoryEntry>();
        for (int offset = 0; offset + 128 <= directoryBytes.Length; offset += 128)
        {
            var entry = directoryBytes.AsSpan(offset, 128);
            byte objectType = entry[66];
            if (objectType == 0) continue;
            ushort nameLength = BinaryPrimitives.ReadUInt16LittleEndian(entry[64..]);
            if (nameLength < 2 || nameLength > 64)
                throw new InvalidDataException($"Invalid CFB directory name length {nameLength}.");
            string name = Encoding.Unicode.GetString(entry[..(nameLength - 2)]);
            uint startSector = BinaryPrimitives.ReadUInt32LittleEndian(entry[116..]);
            ulong size = BinaryPrimitives.ReadUInt64LittleEndian(entry[120..]);
            entries.Add(new DirectoryEntry(name, objectType, startSector, size));
        }
        return entries;
    }

    private sealed record DirectoryEntry(string Name, byte ObjectType, uint StartSector, ulong Size);
}
