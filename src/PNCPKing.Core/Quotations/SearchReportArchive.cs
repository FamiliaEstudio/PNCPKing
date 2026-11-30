using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using PNCPKing.Core.Models;
using PNCPKing.Core.Search;

namespace PNCPKing.Core.Quotations;

// One delete-on-close data file; a fixed-width index is added if criterion headers also leave RAM.
internal sealed class SearchReportArchive
{
    internal const int BlockSize = 64;
    private const int QueueLimit = 128;
    private readonly object _gate = new();
    private readonly Queue<Action> _work = new();
    private Task _draining = Task.CompletedTask;
    private bool _running;
    private Exception? _failure;
    private FileStream? _data, _index;
    private long _end, _readBytes, _writtenBytes, _reads, _writes;

    internal SearchReportFileIo Measure() =>
        new(Interlocked.Read(ref _reads), Interlocked.Read(ref _readBytes), Interlocked.Read(ref _writes), Interlocked.Read(ref _writtenBytes));

    internal sealed record Header(int Id, SearchEntry Entry, QuotationItemSearchCheckpoint? Position,
        DateTimeOffset GroupStart, DateTimeOffset? GroupEnd, string Note, bool Sealed, int GroupFirst, int GroupSize,
        long First = -1, long Last = -1, int Additional = 0);

    internal sealed class Series(SearchReportArchive archive, long first = -1, long last = -1)
    {
        internal long First = first, Last = last;
        internal bool Failed => archive.Failed;
        internal Task? Backpressure => archive.Backpressure;
        internal bool Append(DocumentedResult[] rows) => archive.Post(() => archive.WriteRows(this, rows));
        internal IEnumerable<DocumentedResult> Read(int count)
        {
            if (count == 0) yield break;
            archive.WaitForWrites();
            var offset = First;
            while (count > 0)
            {
                if (offset < 0) throw new InvalidDataException("O arquivo temporário terminou antes do retorno documentado.");
                var block = archive.ReadBlock(offset);
                offset = block.Next;
                using var reader = new BinaryReader(new MemoryStream(block.Bytes, writable: false));
                var length = reader.ReadInt32();
                if (length is < 1 or > BlockSize) throw new InvalidDataException("Bloco de resultados inválido.");
                for (var i = 0; i < length && count > 0; i++, count--)
                {
                    var description = reader.ReadString();
                    long? price = reader.ReadBoolean() ? reader.ReadInt64() : null;
                    DateOnly? date = reader.ReadBoolean() ? DateOnly.FromDayNumber(reader.ReadInt32()) : null;
                    yield return new(description, price, date, reader.ReadString());
                }
            }
        }
    }

    internal bool Failed { get { lock (_gate) return _failure != null; } }
    internal Task? Backpressure { get { lock (_gate) return _work.Count >= QueueLimit / 4 ? _draining : null; } }

    private bool Post(Action work)
    {
        lock (_gate)
        {
            // Readers yield between pages at the low watermark. The hard bound also protects a single
            // unusually large returned page. The writer never takes a journal or dispatcher lock.
            while (_work.Count >= QueueLimit && _failure == null) Monitor.Wait(_gate);
            if (_failure != null) return false;
            _work.Enqueue(work);
            if (!_running) { _running = true; _draining = Task.Run(Drain); }
            return true;
        }
    }

    private void Drain()
    {
        try
        {
            while (true)
            {
                Action work;
                lock (_gate)
                {
                    if (!_work.TryDequeue(out work!)) { _running = false; return; }
                    Monitor.PulseAll(_gate);
                }
                work();
            }
        }
        catch (Exception error)
        {
            lock (_gate) { _failure = error; _work.Clear(); _running = false; Monitor.PulseAll(_gate); }
        }
    }

    private void WaitForWrites()
    {
        Task fence;
        lock (_gate) fence = _draining;
        fence.GetAwaiter().GetResult();
        lock (_gate) if (_failure != null)
            throw new IOException("Não foi possível guardar todos os dados no arquivo temporário do relatório.", _failure);
    }

    private static FileStream NewFile() => new(
        Path.Combine(Path.GetTempPath(), "PNCPKing-relatorio-" + Guid.NewGuid().ToString("N") + ".tmp"),
        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete, 1,
        FileOptions.DeleteOnClose | FileOptions.RandomAccess);

    private long WriteBlock(byte[] payload)
    {
        _data ??= NewFile();
        var offset = _end;
        var block = new byte[12 + payload.Length];
        BinaryPrimitives.WriteInt64LittleEndian(block, -1);
        BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(8), payload.Length);
        payload.CopyTo(block, 12);
        WriteAt(_data, block, offset);
        _end += block.Length;
        return offset;
    }

    private void WriteAt(FileStream file, ReadOnlySpan<byte> bytes, long offset)
    {
        RandomAccess.Write(file.SafeFileHandle, bytes, offset);
        Interlocked.Increment(ref _writes);
        Interlocked.Add(ref _writtenBytes, bytes.Length);
    }

    private void ReadExactly(FileStream file, Span<byte> bytes, long offset)
    {
        while (!bytes.IsEmpty)
        {
            var read = RandomAccess.Read(file.SafeFileHandle, bytes, offset);
            Interlocked.Increment(ref _reads);
            Interlocked.Add(ref _readBytes, read);
            if (read == 0) throw new EndOfStreamException("O arquivo temporário do relatório está incompleto.");
            bytes = bytes[read..];
            offset += read;
        }
    }

    private (long Next, byte[] Bytes) ReadBlock(long offset)
    {
        Span<byte> prefix = stackalloc byte[12];
        var file = _data ?? throw new InvalidDataException("O arquivo temporário do relatório está indisponível.");
        ReadExactly(file, prefix, offset);
        var length = BinaryPrimitives.ReadInt32LittleEndian(prefix[8..]);
        if (length is < 1 or > 262144) throw new InvalidDataException("Tamanho de bloco inválido.");
        var bytes = new byte[length];
        ReadExactly(file, bytes, offset + 12);
        return (BinaryPrimitives.ReadInt64LittleEndian(prefix), bytes);
    }

    private void WriteOffset(FileStream file, long position, long value)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        WriteAt(file, bytes, position);
    }

    private void WriteRows(Series series, DocumentedResult[] rows)
    {
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(rows.Length);
            foreach (var row in rows)
            {
                writer.Write(row.Description);
                writer.Write(row.ScaledValue.HasValue);
                if (row.ScaledValue is long price) writer.Write(price);
                writer.Write(row.Date.HasValue);
                if (row.Date is DateOnly date) writer.Write(date.DayNumber);
                writer.Write(row.Status);
            }
        }
        var offset = WriteBlock(buffer.ToArray());
        if (series.Last < 0) series.First = offset;
        else WriteOffset(_data!, series.Last, offset);
        series.Last = offset;
    }

    internal bool Save(Header[] headers) => Post(() =>
    {
        _index ??= NewFile();
        foreach (var h in headers)
        {
            var stored = h with { First = h.Entry.Overflow?.First ?? -1, Last = h.Entry.Overflow?.Last ?? -1,
                Additional = h.Entry.OverflowCount };
            var position = WriteBlock(JsonSerializer.SerializeToUtf8Bytes(stored, Options));
            WriteOffset(_index, 8L * h.Id, position + 1);
        }
    });

    internal Header ReadHeader(int id)
    {
        WaitForWrites();
        Span<byte> slot = stackalloc byte[8];
        ReadExactly(_index ?? throw new InvalidDataException("Índice do relatório indisponível."), slot, 8L * id);
        var position = BinaryPrimitives.ReadInt64LittleEndian(slot) - 1;
        if (position < 0) throw new InvalidDataException("Critério ausente no arquivo temporário.");
        var header = JsonSerializer.Deserialize<Header>(ReadBlock(position).Bytes, Options)
            ?? throw new InvalidDataException("Critério inválido no arquivo temporário.");
        if (header.Id != id) throw new InvalidDataException("A ordem dos critérios no arquivo temporário divergiu.");
        return header.Additional == 0 ? header : header with
        {
            Entry = header.Entry with { Overflow = new Series(this, header.First, header.Last), OverflowCount = header.Additional }
        };
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        IgnoreReadOnlyProperties = true, Converters = { new GeographyConverter() }
    };

    private sealed class GeographyConverter : JsonConverter<SearchGeoFilter>
    {
        public override void Write(Utf8JsonWriter writer, SearchGeoFilter geo, JsonSerializerOptions options) =>
            writer.WriteStringValue(geo.Kind == SearchGeoFilterKind.State ? geo.Uf : geo.Kind.ToString());

        public override SearchGeoFilter Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.GetString() switch
            {
                nameof(SearchGeoFilterKind.All) => SearchGeoFilter.All,
                nameof(SearchGeoFilterKind.Southeast) => SearchGeoFilter.Southeast,
                nameof(SearchGeoFilterKind.NearRibeirao) => SearchGeoFilter.NearRibeirao,
                { Length: 2 } uf => SearchGeoFilter.State(uf),
                _ => throw new InvalidDataException("Recorte geográfico inválido no arquivo temporário.")
            };
    }
}
