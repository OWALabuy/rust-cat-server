// Pure-file checkpoint for row-array ledgers using RecordJournal's durable frame format.
// Snapshot text is UTF8, with an optional UTF8 BOM; output is UTF8 without BOM.
// Background work receives frozen read handles and immutable schema strings only. It never
// reads plugin instances, game objects, mutable ledgers or a publisher callback.
private static class FrozenJournalCheckpoint
{
    public const int MaximumRecordBytes = 1024 * 1024;
    public const int MaximumSnapshotValueBytes = 128 * MaximumRecordBytes; // Legacy pretty JSON can expand an otherwise legal <=1MiB compact row.
    public const long MaximumSegmentBytes = 64L * 1024 * 1024;
    public const long MaximumSnapshotBytes = 4L * 1024 * 1024 * 1024; // Explicit history capacity, not a native/API limit.
    private static readonly System.Text.Encoding Utf8 = new System.Text.UTF8Encoding(false, true);
    public const long MaximumOverlayBytes = 2L * MaximumSegmentBytes;
    public const int MaximumOverlayKeys = 262144, MaximumSnapshotRows = 1000000;
    public sealed class BusyException : System.IO.IOException
    { public BusyException(System.Exception inner) : base("A frozen checkpoint worker still holds the file lease.", inner) { } }
    public sealed class RowArray
    {
        public readonly string Property, Prefix, IdProperty;
        public RowArray(string property, string prefix, string idProperty)
        { Property = property; Prefix = prefix; IdProperty = idProperty; }
    }
    public sealed class Schema
    {
        public string SequenceProperty = "Sequence", ScopeProperty = "Epoch";
        public RowArray[] Arrays;
        public System.Collections.Generic.Dictionary<string, string> Metadata;
        public System.Collections.Generic.Dictionary<string, string> ExpectedHeaders;
    }
    internal sealed class Input : System.IDisposable
    {
        public System.IO.FileStream Stream;
        public long Length;
        public void Dispose() { Stream?.Dispose(); }
    }
    public sealed class Job
    {
        public readonly string Scope, OutputPath;
        public readonly long BaseSequence, Sequence;
        public volatile bool Cancelled, Completed;
        public string Error;
        public long Rows, JournalBytes, OutputBytes;
        internal long IndexBytes;
        public double Milliseconds;
        internal readonly Schema schema;
        internal readonly Input snapshot, previous, active;
        internal readonly System.IO.FileStream lease;
        internal Job(string scope, string output, long baseline, long sequence, Schema schema, Input snapshot, Input previous, Input active, System.IO.FileStream lease)
        { Scope = scope; OutputPath = output; BaseSequence = baseline; Sequence = sequence; this.schema = schema; this.snapshot = snapshot; this.previous = previous; this.active = active; this.lease = lease; }
        public void Cancel()
        {
            Cancelled = true;
            if (Completed) DeleteOwnOutput();
        }
        internal void DeleteOwnOutput() { try { if (System.IO.File.Exists(OutputPath)) System.IO.File.Delete(OutputPath); } catch { } }
    }
    private sealed class Overlay
    {
        public readonly System.Collections.Generic.Dictionary<string, byte[]> Values = new System.Collections.Generic.Dictionary<string, byte[]>(System.StringComparer.Ordinal);
        public readonly System.Collections.Generic.List<string> Order = new System.Collections.Generic.List<string>();
        public long Bytes;
        public void Put(string key, Newtonsoft.Json.Linq.JToken value)
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(value.ToString(Newtonsoft.Json.Formatting.None));
            if (bytes.Length > MaximumRecordBytes) throw new System.IO.InvalidDataException("Checkpoint record exceeds journal frame capacity.");
            if (Values.TryGetValue(key, out var old)) Bytes -= old.Length;
            else { if (Values.Count >= MaximumOverlayKeys) throw new System.IO.InvalidDataException("Checkpoint overlay key capacity exceeded."); Order.Add(key); }
            if (Bytes + bytes.Length > MaximumOverlayBytes) throw new System.IO.InvalidDataException("Checkpoint overlay byte capacity exceeded.");
            Values[key] = bytes; Bytes += bytes.Length;
        }
    }
    private static Schema FreezeSchema(Schema source)
    {
        if (source == null || source.Arrays == null || source.Arrays.Length == 0 || source.Arrays.Length > 32 || source.Metadata == null || source.ExpectedHeaders == null || source.Metadata.Count > 4096 || source.ExpectedHeaders.Count > 4096 ||
            string.IsNullOrEmpty(source.SequenceProperty) || string.IsNullOrEmpty(source.ScopeProperty)) throw new System.IO.InvalidDataException("Invalid frozen checkpoint schema.");
        var arrays = new RowArray[source.Arrays.Length]; var properties = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);
        var prefixes = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);
        for (int i = 0; i < arrays.Length; i++)
        {
            var row = source.Arrays[i];
            if (row == null || string.IsNullOrEmpty(row.Property) || string.IsNullOrEmpty(row.Prefix) || string.IsNullOrEmpty(row.IdProperty) || !properties.Add(row.Property) || row.Property == source.SequenceProperty || row.Property == source.ScopeProperty || !prefixes.Add(row.Prefix)) throw new System.IO.InvalidDataException("Invalid checkpoint row-array rule.");
            arrays[i] = new RowArray(row.Property, row.Prefix, row.IdProperty);
        }
        foreach (var pair in source.Metadata) if (string.IsNullOrEmpty(pair.Key) || string.IsNullOrEmpty(pair.Value) || !properties.Add(pair.Value) || pair.Value == source.SequenceProperty || pair.Value == source.ScopeProperty || source.ExpectedHeaders.ContainsKey(pair.Value)) throw new System.IO.InvalidDataException("Invalid checkpoint metadata rule.");
        return new Schema { SequenceProperty = source.SequenceProperty, ScopeProperty = source.ScopeProperty, Arrays = arrays,
            Metadata = new System.Collections.Generic.Dictionary<string, string>(source.Metadata, System.StringComparer.Ordinal),
            ExpectedHeaders = new System.Collections.Generic.Dictionary<string, string>(source.ExpectedHeaders, System.StringComparer.Ordinal) };
    }
    private static Input OpenInput(string path, bool required, long limit = -1)
    {
        if (!System.IO.File.Exists(path))
        { if (required || limit > 0) throw new System.IO.FileNotFoundException("Checkpoint input is missing.", path); return null; }
        var stream = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read,
            System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete, 65536, System.IO.FileOptions.SequentialScan);
        try
        {
            long length = stream.Length;
            if (limit >= 0 && length != limit) throw new System.IO.InvalidDataException("Journal byte length differs from acknowledged prefix.");
            return new Input { Stream = stream, Length = limit < 0 ? length : limit };
        }
        catch { stream.Dispose(); throw; }
    }
    public static Job Start(string snapshotPath, string previousPath, string activePath, string scope, long baseline, long sequence, long activeBytes, Schema schema)
    {
        if (string.IsNullOrEmpty(scope) || baseline < 0 || sequence < baseline || activeBytes < 0 || activeBytes > MaximumSegmentBytes) throw new System.IO.InvalidDataException("Invalid checkpoint input identity.");
        var frozen = FreezeSchema(schema);
        System.IO.FileStream lease = null; Input snapshot = null, previous = null, active = null;
        try
        {
            // The lease bounds workers across plugin reloads. Appends do not acquire it.
            try { lease = new System.IO.FileStream(snapshotPath + ".checkpoint.lock", System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None); }
            catch (System.IO.IOException error) when ((error.HResult & 65535) == 11 || (error.HResult & 65535) == 32 || (error.HResult & 65535) == 33) { throw new BusyException(error); }
            snapshot = OpenInput(snapshotPath, true);
            if (snapshot.Length > MaximumSnapshotBytes) throw new System.IO.InvalidDataException("Snapshot input history byte capacity exceeded.");
            previous = OpenInput(previousPath, false); active = OpenInput(activePath, false, activeBytes);
            if (previous != null && previous.Length > MaximumSegmentBytes) throw new System.IO.InvalidDataException("Previous journal segment capacity exceeded.");
            var job = new Job(scope, snapshotPath + ".checkpoint." + System.Guid.NewGuid().ToString("N") + ".tmp", baseline, sequence, frozen, snapshot, previous, active, lease);
            if (!System.Threading.ThreadPool.QueueUserWorkItem(_ => Merge(job))) throw new System.IO.IOException("Cannot start checkpoint worker.");
            return job;
        }
        catch { snapshot?.Dispose(); previous?.Dispose(); active?.Dispose(); lease?.Dispose(); throw; }
    }
    public static void PublishSnapshot(Job job, string path, string backup)
    {
        if (job == null || !job.Completed || job.Cancelled || job.Error != null) throw new System.InvalidOperationException("Checkpoint result is unavailable.");
        if (System.IO.File.Exists(path)) System.IO.File.Replace(job.OutputPath, path, backup); else System.IO.File.Move(job.OutputPath, path);
    }
    public static void RemoveCoveredPrevious(string previousPath)
    { if (System.IO.File.Exists(previousPath)) System.IO.File.Delete(previousPath); }
    public static void RotateActive(string activePath, string previousPath)
    {
        if (System.IO.File.Exists(previousPath)) throw new System.IO.InvalidDataException("A third journal segment is forbidden.");
        if (System.IO.File.Exists(activePath)) System.IO.File.Move(activePath, previousPath);
        // Missing new active is a valid crash cut. The next append creates it at M+1.
    }
    private static void Check(Job job) { if (job.Cancelled) throw new System.OperationCanceledException("Frozen checkpoint cancelled."); }
    private static Newtonsoft.Json.Linq.JToken Parse(byte[] bytes)
    {
        using (var reader = new RecordReader(Utf8.GetString(bytes)))
            return Newtonsoft.Json.JsonSerializer.Create(new Newtonsoft.Json.JsonSerializerSettings { DateParseHandling = Newtonsoft.Json.DateParseHandling.None, CheckAdditionalContent = true }).Deserialize<Newtonsoft.Json.Linq.JToken>(reader);
    }
    private static RowArray RuleFor(Schema schema, string key)
    { foreach (var row in schema.Arrays) if (key.StartsWith(row.Prefix, System.StringComparison.Ordinal)) return row; return null; }
    private static string RowId(Newtonsoft.Json.Linq.JToken value, RowArray rule)
    {
        if (!(value is Newtonsoft.Json.Linq.JObject obj) || obj[rule.IdProperty]?.Type != Newtonsoft.Json.Linq.JTokenType.String) throw new System.IO.InvalidDataException("Invalid checkpoint row identity.");
        string id = (string)obj[rule.IdProperty];
        if (string.IsNullOrEmpty(id)) throw new System.IO.InvalidDataException("Empty checkpoint row identity.");
        return id;
    }
    private static Newtonsoft.Json.Linq.JToken ParseSnapshot(byte[] raw)
    {
        var value = Parse(raw);
        if (System.Text.Encoding.UTF8.GetByteCount(value.ToString(Newtonsoft.Json.Formatting.None)) > MaximumRecordBytes) throw new System.IO.InvalidDataException("Snapshot compact row/metadata exceeds journal frame capacity.");
        return value;
    }
    private static void Merge(Job job)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            Check(job); var overlay = new Overlay(); long sequence = job.BaseSequence;
            System.Action<string, Newtonsoft.Json.Linq.JToken> apply = (key, value) =>
            {
                Check(job); var rule = RuleFor(job.schema, key);
                if (value == null || value.Type == Newtonsoft.Json.Linq.JTokenType.Null) throw new System.IO.InvalidDataException("Null checkpoint update is not supported by this schema.");
                if (rule != null) { if (key != rule.Prefix + RowId(value, rule)) throw new System.IO.InvalidDataException("Checkpoint journal key/row mismatch."); }
                else if (!job.schema.Metadata.ContainsKey(key)) throw new System.IO.InvalidDataException("Unknown checkpoint journal key.");
                overlay.Put(key, value);
            };
            if (job.previous != null) { sequence = Replay(job.previous.Stream, job.previous.Length, job.Scope, sequence, apply, false, () => Check(job)); job.JournalBytes += job.previous.Length; }
            if (job.active != null) { sequence = Replay(job.active.Stream, job.active.Length, job.Scope, sequence, apply, false, () => Check(job)); job.JournalBytes += job.active.Length; }
            if (sequence != job.Sequence) throw new System.IO.InvalidDataException("Frozen journal does not reach captured sequence.");
            using (var output = new System.IO.FileStream(job.OutputPath, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None, 65536))
            using (var bounded = new BoundedWriteStream(output))
            using (var text = new System.IO.StreamWriter(bounded, new System.Text.UTF8Encoding(false), 65536))
            using (var writer = new Newtonsoft.Json.JsonTextWriter(text))
            {
                WriteSnapshot(job, overlay, writer); writer.Flush(); text.Flush(); output.Flush(true); job.OutputBytes = output.Length;
            }
            Check(job);
        }
        catch (System.OperationCanceledException) { job.Cancelled = true; }
        catch (System.Exception error) { job.Error = error.ToString(); }
        finally
        {
            job.snapshot.Dispose(); job.previous?.Dispose(); job.active?.Dispose(); job.lease.Dispose();
            job.Milliseconds = watch.Elapsed.TotalMilliseconds;
            job.Completed = true; // Volatile release publishes the immutable result/metrics.
            if (job.Cancelled || job.Error != null) job.DeleteOwnOutput();
        }
    }
    private static void WriteSnapshot(Job job, Overlay overlay, Newtonsoft.Json.JsonTextWriter writer)
    {
        var cursor = new Cursor(job.snapshot.Stream, job.snapshot.Length, () => Check(job)); cursor.Expect('{'); writer.WriteStartObject();
        var properties = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal); bool first = true; long headerBytes = 0;
        while (!cursor.At('}'))
        {
            if (!first) cursor.Expect(','); first = false;
            var nameToken = Parse(cursor.Value(MaximumSnapshotValueBytes));
            if (nameToken?.Type != Newtonsoft.Json.Linq.JTokenType.String) throw new System.IO.InvalidDataException("Invalid snapshot property.");
            string name = (string)nameToken; headerBytes += System.Text.Encoding.UTF8.GetByteCount(name);
            if (headerBytes > MaximumOverlayBytes) throw new System.IO.InvalidDataException("Checkpoint header byte capacity exceeded.");
            if (!properties.Add(name) || properties.Count > 4096) throw new System.IO.InvalidDataException("Duplicate/oversized snapshot root.");
            cursor.Expect(':'); writer.WritePropertyName(name);
            RowArray array = null; foreach (var candidate in job.schema.Arrays) if (candidate.Property == name) { array = candidate; break; }
            if (array != null) { WriteRows(job, overlay, cursor, writer, array); continue; }
            byte[] raw = cursor.Value(MaximumSnapshotValueBytes); var value = ParseSnapshot(raw);
            headerBytes += System.Text.Encoding.UTF8.GetByteCount(value.ToString(Newtonsoft.Json.Formatting.None));
            if (headerBytes > MaximumOverlayBytes) throw new System.IO.InvalidDataException("Checkpoint metadata byte capacity exceeded.");
            if (name == job.schema.SequenceProperty)
            {
                if (value.Type != Newtonsoft.Json.Linq.JTokenType.Integer || (long)value != job.BaseSequence) throw new System.IO.InvalidDataException("Snapshot base sequence changed.");
                writer.WriteValue(job.Sequence); continue;
            }
            if (name == job.schema.ScopeProperty && (value.Type != Newtonsoft.Json.Linq.JTokenType.String || (string)value != job.Scope)) throw new System.IO.InvalidDataException("Snapshot epoch differs from frozen journal.");
            if (job.schema.ExpectedHeaders.TryGetValue(name, out string expected) && (value.Type != Newtonsoft.Json.Linq.JTokenType.String || (string)value != expected)) throw new System.IO.InvalidDataException("Frozen snapshot header changed.");
            foreach (var metadata in job.schema.Metadata)
                if (metadata.Value == name && overlay.Values.TryGetValue(metadata.Key, out var updated)) { raw = updated; overlay.Values.Remove(metadata.Key); break; }
            writer.WriteRawValue(System.Text.Encoding.UTF8.GetString(raw));
        }
        cursor.Expect('}'); cursor.End();
        if (!properties.Contains(job.schema.SequenceProperty) || !properties.Contains(job.schema.ScopeProperty)) throw new System.IO.InvalidDataException("Snapshot identity header missing.");
        foreach (var header in job.schema.ExpectedHeaders) if (!properties.Contains(header.Key)) throw new System.IO.InvalidDataException("Expected snapshot header missing.");
        foreach (var array in job.schema.Arrays) if (!properties.Contains(array.Property)) throw new System.IO.InvalidDataException("Snapshot row array missing.");
        // Older schemas can lack an optional metadata property, but no acknowledged key is lost.
        foreach (var metadata in job.schema.Metadata)
            if (overlay.Values.TryGetValue(metadata.Key, out var raw))
            { writer.WritePropertyName(metadata.Value); writer.WriteRawValue(System.Text.Encoding.UTF8.GetString(raw)); overlay.Values.Remove(metadata.Key); }
        if (overlay.Values.Count != 0) throw new System.IO.InvalidDataException("Unapplied checkpoint journal keys.");
        writer.WriteEndObject();
    }
    private static void WriteRows(Job job, Overlay overlay, Cursor cursor, Newtonsoft.Json.JsonTextWriter writer, RowArray rule)
    {
        cursor.Expect('['); writer.WriteStartArray(); bool first = true;
        var ids = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);
        while (!cursor.At(']'))
        {
            Check(job); if (!first) cursor.Expect(','); first = false;
            byte[] raw = cursor.Value(MaximumSnapshotValueBytes); string id = SnapshotRowId(raw, rule, out string json);
            if (!ids.Add(id) || !CountRow(job, id)) throw new System.IO.InvalidDataException("Duplicate/oversized checkpoint history.");
            string key = rule.Prefix + id;
            if (overlay.Values.TryGetValue(key, out var updated)) { json = Utf8.GetString(updated); overlay.Values.Remove(key); }
            writer.WriteRawValue(json);
        }
        cursor.Expect(']');
        foreach (string key in overlay.Order)
        {
            Check(job); if (!key.StartsWith(rule.Prefix, System.StringComparison.Ordinal) || !overlay.Values.TryGetValue(key, out var raw)) continue;
            string id = RowId(ParseSnapshot(raw), rule);
            if (!ids.Add(id) || !CountRow(job, id)) throw new System.IO.InvalidDataException("Duplicate/oversized appended checkpoint history.");
            writer.WriteRawValue(System.Text.Encoding.UTF8.GetString(raw)); overlay.Values.Remove(key);
        }
        writer.WriteEndArray();
    }
    private static string SnapshotRowId(byte[] raw, RowArray rule, out string json)
    {
        // Unchanged rows are copied verbatim. Validate JSON and its identifier without
        // materializing/re-serializing a full JToken tree for every historical row.
        int whitespace = 0; bool quoted = false, escaped = false;
        foreach (byte next in raw)
        {
            if (quoted) { if (escaped) escaped = false; else if (next == '\\') escaped = true; else if (next == '"') quoted = false; }
            else if (next == '"') quoted = true;
            else if (next == 32 || next == 9 || next == 10 || next == 13) whitespace++;
        }
        if (raw.Length - whitespace > MaximumRecordBytes) throw new System.IO.InvalidDataException("Snapshot compact row exceeds journal frame capacity.");
        json = Utf8.GetString(raw); string id = null; bool closed = false;
        using (var reader = new Newtonsoft.Json.JsonTextReader(new System.IO.StringReader(json)))
        {
            reader.DateParseHandling = Newtonsoft.Json.DateParseHandling.None;
            if (!reader.Read() || reader.TokenType != Newtonsoft.Json.JsonToken.StartObject) throw new System.IO.InvalidDataException("Snapshot row must be an object.");
            while (reader.Read())
            {
                if (reader.TokenType == Newtonsoft.Json.JsonToken.PropertyName && reader.Depth == 1 && (string)reader.Value == rule.IdProperty)
                {
                    if (!reader.Read() || reader.TokenType != Newtonsoft.Json.JsonToken.String || string.IsNullOrEmpty((string)reader.Value)) throw new System.IO.InvalidDataException("Invalid snapshot row identity.");
                    id = (string)reader.Value;
                }
                if (reader.TokenType == Newtonsoft.Json.JsonToken.EndObject && reader.Depth == 0)
                { closed = true; if (reader.Read()) throw new System.IO.InvalidDataException("Additional snapshot row content."); break; }
            }
        }
        if (!closed || id == null) throw new System.IO.InvalidDataException("Snapshot row identity/object incomplete.");
        return id;
    }
    internal sealed class BoundedWriteStream : System.IO.Stream
    {
        private readonly System.IO.Stream inner; private long written;
        internal BoundedWriteStream(System.IO.Stream inner) { this.inner = inner; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => written;
        public override long Position { get => written; set => throw new System.NotSupportedException(); }
        public override void Flush() { inner.Flush(); }
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (count < 0 || written > MaximumSnapshotBytes - count) throw new System.IO.InvalidDataException("Snapshot output history byte capacity exceeded.");
            inner.Write(buffer, offset, count); written += count;
        }
        public override int Read(byte[] buffer, int offset, int count) { throw new System.NotSupportedException(); }
        public override long Seek(long offset, System.IO.SeekOrigin origin) { throw new System.NotSupportedException(); }
        public override void SetLength(long value) { throw new System.NotSupportedException(); }
        // The outer FileStream owns fsync/disposal; closing the text writer cannot hide it.
    }
    private static bool CountRow(Job job, string id)
    {
        job.IndexBytes += System.Text.Encoding.UTF8.GetByteCount(id);
        return ++job.Rows <= MaximumSnapshotRows && job.IndexBytes <= MaximumOverlayBytes;
    }
    private sealed class Cursor
    {
        private readonly System.IO.Stream stream; private readonly long length; private readonly System.Action check;
        private readonly byte[] buffer = new byte[65536]; private int at, count; private long read;
        public Cursor(System.IO.Stream stream, long length, System.Action check)
        {
            this.stream = stream; this.length = length; this.check = check;
            if (Peek() == 0xef) { Take(); if (Take() != 0xbb || Take() != 0xbf) throw new System.IO.InvalidDataException("Invalid UTF8 snapshot BOM."); }
        }
        private int Peek()
        {
            if (at < count) return buffer[at];
            check(); if (read == length) return -1;
            count = stream.Read(buffer, 0, (int)System.Math.Min(buffer.Length, length - read)); at = 0;
            if (count == 0) throw new System.IO.EndOfStreamException("Frozen snapshot truncated."); read += count; return buffer[0];
        }
        private int Take() { int value = Peek(); if (value >= 0) at++; return value; }
        private void White() { while (Peek() == 32 || Peek() == 9 || Peek() == 10 || Peek() == 13) Take(); }
        public bool At(char value) { White(); return Peek() == value; }
        public void Expect(char value) { White(); if (Take() != value) throw new System.IO.InvalidDataException("Invalid frozen snapshot JSON delimiter."); }
        public void End() { White(); if (Peek() >= 0) throw new System.IO.InvalidDataException("Additional frozen snapshot JSON content."); }
        public byte[] Value(int maximum)
        {
            White(); int first = Peek(); if (first < 0) throw new System.IO.EndOfStreamException("Snapshot value missing.");
            using (var value = new System.IO.MemoryStream())
            {
                bool quoted = false, escaped = false; int depth = 0; bool compound = first == '{' || first == '[';
                while (true)
                {
                    // Copy the ordinary bytes of long JSON strings in buffered chunks.
                    // Escapes/quotes still use the exact state machine below; a large name
                    // or prefab must not cost several virtual stream calls per byte.
                    if (quoted && !escaped && Peek() >= 0)
                    {
                        int end = at;
                        while (end < count && buffer[end] != '"' && buffer[end] != '\\') end++;
                        int chunk = end - at;
                        if (chunk > 0)
                        {
                            if (value.Length + chunk > maximum) throw new System.IO.InvalidDataException("Snapshot row/metadata capacity exceeded.");
                            value.Write(buffer, at, chunk); at = end; continue;
                        }
                    }
                    int next = Peek(); if (next < 0) { if (quoted || depth > 0 || value.Length == 0) throw new System.IO.EndOfStreamException("Snapshot value incomplete."); break; }
                    if (!quoted && !compound && value.Length > 0 && (next == ',' || next == ']' || next == '}' || next == ':' || next == 32 || next == 9 || next == 10 || next == 13)) break;
                    if (value.Length >= maximum) throw new System.IO.InvalidDataException("Snapshot row/metadata exceeds journal frame capacity.");
                    Take(); value.WriteByte((byte)next);
                    if (quoted) { if (escaped) escaped = false; else if (next == '\\') escaped = true; else if (next == '"') { quoted = false; if (!compound) break; } }
                    else if (next == '"') quoted = true;
                    else if (next == '{' || next == '[') depth++;
                    else if (next == '}' || next == ']') { if (--depth == 0 && compound) break; }
                    if (depth > 256) throw new System.IO.InvalidDataException("Snapshot nesting limit exceeded.");
                }
                return value.ToArray();
            }
        }
    }
    public static long ReplayFile(string path, string scope, long checkpoint, System.Action<string, Newtonsoft.Json.Linq.JToken> apply, bool allowIncompleteTail)
    {
        using (var input = OpenInput(path, false))
            return input == null ? checkpoint : Replay(input.Stream, input.Length, scope, checkpoint, apply, allowIncompleteTail, () => { });
    }
    private static long Replay(System.IO.Stream stream, long length, string scope, long checkpoint, System.Action<string, Newtonsoft.Json.Linq.JToken> apply, bool allowIncompleteTail, System.Action check)
    {
        if (length > MaximumSegmentBytes) throw new System.IO.InvalidDataException("Frozen journal segment capacity exceeded.");
        long sequence = checkpoint;
        using (var reader = new System.IO.BinaryReader(stream, System.Text.Encoding.UTF8, true))
        using (var hash = System.Security.Cryptography.SHA256.Create())
        {
            while (stream.Position < length)
            {
                check(); if (length - stream.Position < 8) { if (allowIncompleteTail) break; throw new System.IO.InvalidDataException("Frozen journal header incomplete."); }
                int size = reader.ReadInt32(), complement = reader.ReadInt32();
                if (size < 1 || size > MaximumRecordBytes || complement != ~size) throw new System.IO.InvalidDataException("Invalid frozen journal length.");
                if (length - stream.Position < size + 32) { if (allowIncompleteTail) break; throw new System.IO.InvalidDataException("Frozen journal frame incomplete."); }
                byte[] payload = reader.ReadBytes(size), checksum = reader.ReadBytes(32), actual = hash.ComputeHash(payload);
                if (checksum.Length != 32 || payload.Length != size) throw new System.IO.EndOfStreamException("Frozen journal was truncated.");
                for (int i = 0; i < actual.Length; i++) if (actual[i] != checksum[i]) throw new System.IO.InvalidDataException("Frozen journal checksum mismatch.");
                Frame frame;
                using (var json = new RecordReader(Utf8.GetString(payload)))
                    frame = Newtonsoft.Json.JsonSerializer.Create(new Newtonsoft.Json.JsonSerializerSettings { DateParseHandling = Newtonsoft.Json.DateParseHandling.None, CheckAdditionalContent = true }).Deserialize<Frame>(json);
                if (frame == null || frame.Version != 1 || frame.Scope != scope || frame.Sequence < 1 || frame.Values == null || frame.Values.Count < 1 || frame.Values.Count > 4096) throw new System.IO.InvalidDataException("Invalid frozen journal epoch/frame.");
                foreach (var entry in frame.Values) if (string.IsNullOrEmpty(entry.Key)) throw new System.IO.InvalidDataException("Empty frozen journal key.");
                if (frame.Sequence <= checkpoint) continue;
                if (sequence == long.MaxValue || frame.Sequence != sequence + 1) throw new System.IO.InvalidDataException("Frozen journal sequence gap.");
                foreach (var entry in frame.Values) apply(entry.Key, entry.Value);
                sequence = frame.Sequence;
            }
        }
        return sequence;
    }
    // Frame schema/RecordReader copied unchanged from src/shared/RecordJournal.cs.
    // Replay adds strict epoch checks and frozen length bounds; the fixture guards reader drift.
    private sealed class Frame
    {
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public int Version = 1;
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public string Scope;
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public long Sequence;
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JToken> Values;
    }
    // Keep encoded decimal digits without sacrificing very small/large game floats.
    // The default JToken reader also interprets ISO-looking player/item names as dates.
    private sealed class RecordReader : Newtonsoft.Json.JsonTextReader
    {
        private readonly string json;
        private int line = 1, lineStart;
        public RecordReader(string value) : base(new System.IO.StringReader(value))
        { json = value; DateParseHandling = Newtonsoft.Json.DateParseHandling.None; CloseInput = true; }
        private static bool NumberCharacter(char value)
        { return value >= '0' && value <= '9' || value == '+' || value == '-' || value == '.' || value == 'e' || value == 'E'; }
        public override bool Read()
        {
            bool result = base.Read();
            if (!result || TokenType != Newtonsoft.Json.JsonToken.Float || !(Value is double)) return result;
            while (line < LineNumber && lineStart < json.Length)
            {
                while (lineStart < json.Length && json[lineStart] != '\r' && json[lineStart] != '\n') lineStart++;
                if (lineStart < json.Length && json[lineStart++] == '\r' && lineStart < json.Length && json[lineStart] == '\n') lineStart++;
                line++;
            }
            int end = lineStart + LinePosition, start = end;
            if (end > json.Length) return result;
            while (start > lineStart && NumberCharacter(json[start - 1])) start--;
            if (start < end && decimal.TryParse(json.Substring(start, end - start), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out decimal exact) && exact != 0 && (double)exact == (double)Value)
                SetToken(Newtonsoft.Json.JsonToken.Float, exact, false);
            return result;
        }
    }
}
