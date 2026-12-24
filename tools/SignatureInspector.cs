using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace SyncShark.Release {
  /// <summary>What was proven about the timestamp of one signed file.</summary>
  public sealed class TimestampResult {
    public bool Present { get; set; }
    public bool CryptographicallyValid { get; set; }
    public bool IsRfc3161 { get; set; }
    public bool SignatureBound { get; set; }
    public bool ChainEvaluatedAtTokenTime { get; set; }
    public bool ChainValid { get; set; }
    public string TokenTimestampUtc { get; set; } = "";
    public string[] ChainStatuses { get; set; } = Array.Empty<string>();
  }
  /// <summary>Reads Authenticode integrity and RFC 3161 timestamps of the release files. Requires .NET 10; tools/SyncShark.Release.psm1 compiles it.</summary>
  public static class SignatureInspector {
    // WINTRUST_DATA values, wintrust.h.
    const uint UiNone = 2, ChoiceFile = 1, StateVerify = 1, StateClose = 2, CacheOnlyUrlRetrieval = 0x1000;
    static readonly Guid GenericVerifyV2 = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
    // IMAGE_DOS_HEADER, IMAGE_NT_HEADERS and IMAGE_OPTIONAL_HEADER, winnt.h.
    const ushort DosSignature = 0x5a4d, Pe32Magic = 0x10b, Pe32PlusMagic = 0x20b;
    const uint NtSignature = 0x00004550;
    const int NewHeaderOffset = 0x3c, OptionalHeaderOffset = 24, Pe32Directories = 96, Pe32PlusDirectories = 112;
    const int DirectoryBytes = 8, SecurityDirectory = 4;
    const int CertificateHeaderBytes = 8; // WIN_CERTIFICATE before bCertificate, wintrust.h.
    const int MinimumPeBytes = NewHeaderOffset + sizeof(int);
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct TrustFile {
      public uint Size; [MarshalAs(UnmanagedType.LPWStr)] public string Path;
      public IntPtr File, Subject;
    }
    [StructLayout(LayoutKind.Sequential)] struct TrustData {
      public uint Size; public IntPtr Policy, Sip; public uint Ui, Revocation, Choice;
      public IntPtr File; public uint Action; public IntPtr State, Url; public uint Flags, Context; public IntPtr Settings;
    }
    [DllImport("wintrust.dll", ExactSpelling=true)] static extern uint WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
    public static uint VerifyFileIntegrity(string path) {
      var file = new TrustFile { Size=(uint)Marshal.SizeOf<TrustFile>(), Path=path };
      IntPtr pointer=Marshal.AllocHGlobal(Marshal.SizeOf<TrustFile>());
      Marshal.StructureToPtr(file,pointer,false);
      var data=new TrustData { Size=(uint)Marshal.SizeOf<TrustData>(), Ui=UiNone, Choice=ChoiceFile, File=pointer, Action=StateVerify, Flags=CacheOnlyUrlRetrieval };
      var action=GenericVerifyV2;
      try { return WinVerifyTrust(new IntPtr(-1),ref action,ref data); }
      finally { data.Action=StateClose; WinVerifyTrust(new IntPtr(-1),ref action,ref data); Marshal.DestroyStructure<TrustFile>(pointer); Marshal.FreeHGlobal(pointer); }
    }
    const string Rfc3161Attribute = "1.3.6.1.4.1.311.3.3.1";
    const string TstInfoContent = "1.2.840.113549.1.9.16.1.4";
    const string TimestampingEku = "1.3.6.1.5.5.7.3.8";
    public static TimestampResult InspectTimestamp(string path, X509Certificate2 customTrustRoot) {
      var result = new TimestampResult();
      try {
        byte[] cmsBytes = ReadAuthenticode(path);
        var cms = new SignedCms(); cms.Decode(cmsBytes); cms.CheckSignature(true);
        if (cms.SignerInfos.Count != 1) return result;
        var primary = cms.SignerInfos[0];
        CryptographicAttributeObject attr = null;
        foreach (CryptographicAttributeObject candidate in primary.UnsignedAttributes)
          if (candidate.Oid?.Value == Rfc3161Attribute) { if (attr != null) return result; attr = candidate; }
        if (attr == null || attr.Values.Count != 1) return result;
        return InspectTimestampToken(attr.Values[0].RawData, primary, customTrustRoot);
      } catch { return result; }
    }
    static TimestampResult InspectTimestampToken(byte[] encodedToken, SignerInfo primary,
        X509Certificate2 customTrustRoot) {
      var result = new TimestampResult { Present = true };
      try {
        if (!Rfc3161TimestampToken.TryDecode(encodedToken, out Rfc3161TimestampToken token, out int consumed) ||
            token == null || consumed != encodedToken.Length) return result;
        var stamp = token.AsSignedCms(); stamp.CheckSignature(true);
        result.CryptographicallyValid = true;
        if (stamp.ContentInfo.ContentType?.Value != TstInfoContent || stamp.SignerInfos.Count != 1) return result;
        var tokenInfo = token.TokenInfo;
        if (tokenInfo.Version != 1 || tokenInfo.GetSerialNumber().Length == 0 ||
            !CryptographicOperations.FixedTimeEquals(tokenInfo.Encode(), stamp.ContentInfo.Content)) return result;
        result.IsRfc3161 = true;
        result.TokenTimestampUtc = tokenInfo.Timestamp.UtcDateTime.ToString("O");
        if (!token.VerifySignatureForSignerInfo(primary, out X509Certificate2 cert, stamp.Certificates) || cert == null)
          return result;
        result.SignatureBound = true;
        if (!HasCriticalExclusiveTimestampingEku(cert)) return result;
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = customTrustRoot == null ? X509RevocationMode.Online : X509RevocationMode.NoCheck;
        chain.ChainPolicy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid(TimestampingEku));
        chain.ChainPolicy.VerificationTime = tokenInfo.Timestamp.UtcDateTime;
        if (chain.ChainPolicy.VerificationTimeIgnored) return result;
        result.ChainEvaluatedAtTokenTime = true;
        if (customTrustRoot != null) {
          chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
          chain.ChainPolicy.CustomTrustStore.Add(customTrustRoot);
        }
        foreach (X509Certificate2 embedded in stamp.Certificates)
          chain.ChainPolicy.ExtraStore.Add(embedded);
        result.ChainValid = chain.Build(cert);
        var statuses = new string[chain.ChainStatus.Length];
        for (int i = 0; i < chain.ChainStatus.Length; i++) statuses[i] = chain.ChainStatus[i].Status.ToString();
        result.ChainStatuses = statuses;
        return result;
      } catch { return result; }
    }
    static bool HasCriticalExclusiveTimestampingEku(X509Certificate2 cert) {
      X509EnhancedKeyUsageExtension timestampEku = null;
      foreach (X509Extension extension in cert.Extensions) {
        if (extension.Oid?.Value != "2.5.29.37") continue;
        if (timestampEku != null || !extension.Critical) return false;
        timestampEku = extension as X509EnhancedKeyUsageExtension ??
          new X509EnhancedKeyUsageExtension(extension, extension.Critical);
      }
      return timestampEku != null && timestampEku.EnhancedKeyUsages.Count == 1 &&
        timestampEku.EnhancedKeyUsages[0].Value == TimestampingEku;
    }
    static byte[] ReadAuthenticode(string path) {
      var extension = Path.GetExtension(path);
      if (string.Equals(extension, ".msix", StringComparison.OrdinalIgnoreCase)) {
        using var file=File.OpenRead(path); using var archive=new ZipArchive(file,ZipArchiveMode.Read);
        ZipArchiveEntry signature=null;
        foreach(var entry in archive.Entries) if (string.Equals(entry.FullName,"AppxSignature.p7x",StringComparison.OrdinalIgnoreCase)) {
          if(signature!=null || entry.FullName!="AppxSignature.p7x" || entry.Length<5) throw new InvalidDataException();
          signature=entry;
        }
        if(signature==null) throw new InvalidDataException();
        using var input=signature.Open(); var bytes=new byte[checked((int)signature.Length)]; input.ReadExactly(bytes);
        if(bytes[0]!='P' || bytes[1]!='K' || bytes[2]!='C' || bytes[3]!='X') throw new InvalidDataException();
        return bytes[4..];
      }
      byte[] pe = File.ReadAllBytes(path);
      if (pe.Length < MinimumPeBytes || BitConverter.ToUInt16(pe, 0) != DosSignature) throw new InvalidDataException();
      int header = BitConverter.ToInt32(pe, NewHeaderOffset);
      if (header < 0 || header + OptionalHeaderOffset >= pe.Length || BitConverter.ToUInt32(pe, header) != NtSignature) throw new InvalidDataException();
      int optional = header + OptionalHeaderOffset; ushort magic = BitConverter.ToUInt16(pe, optional);
      int directory = optional + (magic == Pe32PlusMagic ? Pe32PlusDirectories : magic == Pe32Magic ? Pe32Directories : throw new InvalidDataException());
      int security = directory + DirectoryBytes * SecurityDirectory;
      int offset = checked((int)BitConverter.ToUInt32(pe, security));
      int size = checked((int)BitConverter.ToUInt32(pe, security + sizeof(uint)));
      if (offset <= 0 || size < CertificateHeaderBytes || offset + size > pe.Length) throw new InvalidDataException();
      int length = checked((int)BitConverter.ToUInt32(pe, offset));
      if (length < CertificateHeaderBytes || length > size) throw new InvalidDataException();
      return pe[(offset + CertificateHeaderBytes)..(offset + length)];
    }
  }
}
