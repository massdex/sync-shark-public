using System.Globalization;
using System.Security.AccessControl;

namespace SyncShark.Core.Tests.TestDoubles;

/// <summary>Refuses access to a file or folder for a check, and restores its access rights.</summary>
internal static class AclFixture
{
    /// <summary>SYNCHRONIZE | FILE_READ_ATTRIBUTES: the access the per-file metadata read requests.</summary>
    internal const uint MetadataAccess = 0x00100000 | 0x80;

    /// <summary>Prepend a World deny ACE for <paramref name="mask"/>; return the original descriptor to restore.</summary>
    internal static byte[] Deny(string path, uint mask)
    {
        var info = new FileInfo(path);
        const AccessControlSections sections = AccessControlSections.Access;
        var security = info.GetAccessControl(sections);
        var original = security.GetSecurityDescriptorBinaryForm();
        var sddl = security.GetSecurityDescriptorSddlForm(sections);
        var ace = "(D;;0x" + mask.ToString("x8", CultureInfo.InvariantCulture) + ";;;WD)";
        var at = sddl.IndexOf('(');
        security.SetSecurityDescriptorSddlForm(at < 0 ? sddl + ace : sddl[..at] + ace + sddl[at..], sections);
        info.SetAccessControl(security);
        return original;
    }

    internal static void Restore(string path, byte[] original)
    {
        var info = new FileInfo(path);
        const AccessControlSections sections = AccessControlSections.Access;
        var security = info.GetAccessControl(sections);
        security.SetSecurityDescriptorBinaryForm(original, sections);
        info.SetAccessControl(security);
    }
}
