using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

// Read CLR manifest resources as PE data, never by loading the signed assembly.
public static class ReleaseResources
{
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
