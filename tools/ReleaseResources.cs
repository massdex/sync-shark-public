using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

// Read CLR manifest resources as PE data, never by loading the signed assembly.
public static class ReleaseResources
{
    public static IEnumerable<KeyValuePair<string,byte[]>> Read(byte[] image)
    {
        using var stream = new MemoryStream(image,false);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader(); var resources = pe.PEHeaders.CorHeader.ResourcesDirectory;
        var block = pe.GetSectionData(resources.RelativeVirtualAddress);
        foreach (var handle in metadata.ManifestResources) {
            var resource = metadata.GetManifestResource(handle);
            if (!resource.Implementation.IsNil) throw new InvalidDataException("External setup resource.");
            int start = checked((int)resource.Offset);
            var reader = block.GetReader(start,checked(resources.Size-start));
            var size = reader.ReadInt32();
            yield return new(metadata.GetString(resource.Name),reader.ReadBytes(size));
        }
    }
}
