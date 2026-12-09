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
        var departure = events.Single(e => (e.Mask & 0x40) != 0 && e.Path == source);
        var arrival = events.Single(e => (e.Mask & 0x80) != 0 && e.Path == target && e.Arrival);
        Check.Require(departure.Cookie != 0 && departure.Cookie == arrival.Cookie, nameof(arrival.Cookie));
        const string next = target + child + "/new";
        File.WriteAllText(Path.Combine(root, next), "observed");
        events.Clear();
        Check.Require(Drain(queue, events) && events.Any(e => e.Path == next), next);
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
                if (name != null) events.Add((mask, cookie, PathNames.Child(folder, name), arrival));
            }
        }
        return false;
    }
}
