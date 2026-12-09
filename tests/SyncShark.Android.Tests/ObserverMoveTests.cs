using System.Buffers.Binary;
using SyncShark.Android.Storage;

namespace SyncShark.Android.Tests;

/// <summary>Runs the real kernel queue on the emulator's shared storage, without a recovery walk.</summary>
internal static class ObserverMoveTests
{
    internal static void Run(Context context, bool outside)
    {
        using var disk = new TestStorage(context);
        var root = Directory.CreateDirectory(Path.Combine(disk.Root, "root")).FullName;
        const string source = "parent/before", child = "/child", target = "after";
        Directory.CreateDirectory(Path.Combine(root, source + child));
        using var queue = new InotifyQueue(root, SettingsParser.Load().JournalPageBufferBytes);
        foreach (var folder in new[] { "", "parent", source, source + child })
            Check.Require(queue.Watch(folder), folder);
        Directory.Move(Path.Combine(root, source), Path.Combine(outside ? disk.Root : root, target));
        var events = new List<(uint Mask, uint Cookie, string Path, bool Arrival)>();
        bool covered = Drain(queue, events);
        if (outside) { Check.Require(!covered, nameof(outside)); return; }
        Check.Require(covered, nameof(covered));
        Check.Require(events.Single(e => (e.Mask & 0x800) != 0).Path == string.Empty, nameof(covered));
        var departure = events.Single(e => (e.Mask & 0x40) != 0 && e.Path == source);
        var arrival = events.Single(e => (e.Mask & 0x80) != 0 && e.Path == target && e.Arrival);
        Check.Require(departure.Cookie != 0 && departure.Cookie == arrival.Cookie, nameof(arrival.Cookie));
        const string next = target + child + "/new";
        File.WriteAllText(Path.Combine(root, next), "observed");
        events.Clear();
        Check.Require(Drain(queue, events) && events.Any(e => e.Path == next), next);
        Interleaved(queue, root, target, source, child);
    }

    // Capture actual kernel records, then replay a legal interleaving without relying on scheduler timing.
    private static void Interleaved(InotifyQueue queue, string root, string from, string to, string child)
    {
        Directory.Move(Path.Combine(root, from), Path.Combine(root, to));
        var next = to + child + "/interleaved";
        File.WriteAllText(Path.Combine(root, "sibling"), from);
        File.WriteAllText(Path.Combine(root, next), to);
        var records = new List<byte[]>();
        while (true)
        {
            Check.Require(queue.Read(out var bytes), nameof(queue.Read));
            if (bytes.IsEmpty) break;
            while (!bytes.IsEmpty)
            {
                const int header = 4 * sizeof(uint);
                int size = header + BinaryPrimitives.ReadInt32LittleEndian(bytes[(header - sizeof(uint))..]);
                records.Add(bytes[..size].ToArray());
                bytes = bytes[size..];
            }
        }
        uint Mask(byte[] row) => BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(sizeof(uint)));
        string? Decode(byte[] row)
        {
            var bytes = row.AsSpan();
            Check.Require(queue.Decode(ref bytes, out var folder, out var name, out _), nameof(queue.Decode));
            return name == null ? null : PathNames.Child(folder, name);
        }
        Check.Require(Decode(records.Single(r => (Mask(r) & 0x40) != 0)) == from, from);
        Check.Require(queue.Read(out var empty) && empty.IsEmpty && queue.AwaitingDestination, nameof(queue.AwaitingDestination));
        var writes = records.Where(r => (Mask(r) & (0x40 | 0x80 | 0x800)) == 0).ToArray();
        var sibling = BinaryPrimitives.ReadInt32LittleEndian(writes.First());
        foreach (var row in writes.Where(r => BinaryPrimitives.ReadInt32LittleEndian(r) == sibling))
            Check.Require(Decode(row) == "sibling", nameof(sibling));
        Check.Require(Decode(records.Single(r => (Mask(r) & 0x80) != 0)) == to, to);
        var children = writes.Where(r => BinaryPrimitives.ReadInt32LittleEndian(r) != sibling).ToArray();
        Check.Require(children.Length != 0, next);
        foreach (var row in children) Check.Require(Decode(row) == next, next);
        var self = records.Single(r => (Mask(r) & 0x800) != 0);
        BinaryPrimitives.WriteUInt32LittleEndian(self.AsSpan(sizeof(uint)), Mask(self) | 0x40000000); // Replay IN_ISDIR even on kernels that omit it.
        Check.Require(Decode(self) == null, nameof(self));
    }

    private static bool Drain(InotifyQueue queue, List<(uint, uint, string, bool)> events)
    {
        while (queue.Read(out var bytes))
        {
            if (bytes.IsEmpty) return true;
            while (!bytes.IsEmpty)
            {
                // Inspect the kernel's bytes independently of the production pair decision.
                uint mask = BinaryPrimitives.ReadUInt32LittleEndian(bytes[sizeof(uint)..]);
                uint cookie = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(2 * sizeof(uint))..]);
                if (!queue.Decode(ref bytes, out var folder, out var name, out var arrival)) return false;
                if (name != null || (mask & 0x800) != 0) events.Add((mask, cookie, name == null ? string.Empty : PathNames.Child(folder, name), arrival));
            }
        }
        return false;
    }
}
