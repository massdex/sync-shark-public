using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;

/// <summary>Reads CLR manifest resources as PE data, never by loading the signed assembly. Requires .NET 10.</summary>
public static class ReleaseResources
{
    /// <summary>True when the bytes are a complete PE image with sections.</summary>
    public static bool IsPortableExecutable(byte[] image)
    {
        using var stream = new MemoryStream(image, false);
        using var pe = new PEReader(stream);
        try {
            var headers = pe.PEHeaders;
            if (headers.PEHeader == null || headers.SectionHeaders.IsEmpty) return false;
            foreach (var section in headers.SectionHeaders)
                if (section.PointerToRawData < 0 || section.SizeOfRawData < 0 ||
                    (long)section.PointerToRawData + section.SizeOfRawData > image.Length) return false;
            return true;
        } catch (BadImageFormatException) { return false; }
    }

    /// <summary>Copies of every embedded resource by name.</summary>
    public static IEnumerable<KeyValuePair<string,byte[]>> Read(byte[] image)
    {
        foreach (var pair in ReadSlices(image)) yield return new(pair.Key, pair.Value.AsSpan().ToArray());
    }

    /// <summary>Every embedded resource as a slice of the image, so a large payload is not copied.</summary>
    public static IEnumerable<KeyValuePair<string,ArraySegment<byte>>> ReadSlices(byte[] image)
    {
        using var pe = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(image));
        var metadata = pe.GetMetadataReader();
        if (metadata.ManifestResources.Count == 0) yield break;
        var resources = pe.PEHeaders.CorHeader.ResourcesDirectory;
        if (!pe.PEHeaders.TryGetDirectoryOffset(resources, out int offset)) throw new BadImageFormatException();
        var block = pe.GetSectionData(resources.RelativeVirtualAddress);
        foreach (var handle in metadata.ManifestResources) {
            var resource = metadata.GetManifestResource(handle);
            if (!resource.Implementation.IsNil) throw new InvalidDataException("External setup resource.");
            int start = checked((int)resource.Offset);
            var reader = block.GetReader(start,checked(resources.Size-start));
            var size = reader.ReadInt32();
            if (size < 0 || size > reader.RemainingBytes) throw new BadImageFormatException();
            yield return new(metadata.GetString(resource.Name), new(image, checked(offset + start + sizeof(int)), size));
        }
    }
}
