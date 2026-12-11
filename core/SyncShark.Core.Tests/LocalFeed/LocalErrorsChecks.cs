namespace SyncShark.Core.Tests.LocalFeed;

/// <summary>Checks the LocalErrors adapter against observed outcomes.</summary>
public static class LocalErrorsChecks
{
    public static Task Run()
    {
        var locked=new System.ComponentModel.Win32Exception(32); var denied=new UnauthorizedAccessException();
        Check.Require(LocalErrors.IsFileFailure(locked) && !LocalErrors.IsManagedIoFailure(locked) && LocalErrors.IsManagedIoFailure(denied),"Native and managed failure families conflated");
        Check.Require(LocalErrors.Cause(new IOException("locked",locked),TextKey.ReadLocalFailed)==TextKey.FailLocalInUse && LocalErrors.Cause(new System.ComponentModel.Win32Exception(112),TextKey.ReadLocalFailed)==TextKey.FailLocalNoSpace,"Native cause lost");
        Check.Require(LocalErrors.RootReadCause(denied)==TextKey.RootLocalAccessDenied && LocalErrors.RootReadCause(new ChangedUnderneathException("root"))==TextKey.RootLocalIdentityChanged && LocalErrors.RootReadCause(new ArgumentException()) is null,"Root-read cause lost");
        Check.Require(LocalErrors.RootReadCause(new DirectoryNotFoundException())==TextKey.LocalRootMissing && LocalErrors.RootReadCause(new System.ComponentModel.Win32Exception(2))==TextKey.LocalRootMissing,"A missing root was not classified as missing");
        return Task.CompletedTask;
    }
}
