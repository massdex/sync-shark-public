using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.Text;

/// <summary>What a notice tells the user comes from a list of keys, not from the first letters of a name.</summary>
public sealed class NoticeKeysTests
{
    /// <summary>A key informs, says that its item did not sync, or is in neither list; the values behind it do not matter.</summary>
    [Theory]
    [InlineData(nameof(TextKey.InfoFolderKept), true, false)]
    [InlineData(nameof(TextKey.InfoMovedTwice) + "\told.txt", true, false)]
    [InlineData(nameof(TextKey.FailLocalInUse), false, true)]
    [InlineData(nameof(TextKey.FailNameForbidden) + "\ta:b", false, true)]
    [InlineData(nameof(TextKey.RecycleFailed), false, false)]
    [InlineData(nameof(TextKey.FailureCode), false, false)] // A part of a sentence, never a notice.
    [InlineData("InfoUnknown", false, false)]
    [InlineData("FailUnknown", false, false)]
    [InlineData("", false, false)]
    public void Each_notice_informs_or_did_not_sync_or_neither(string notice, bool informs, bool notSynced) =>
        Assert.Equal((informs, notSynced), (NoticeKeys.Informs(notice), NoticeKeys.NotSynced(notice)));

    /// <summary>A key added for a notice is placed in one of the two lists.</summary>
    [Fact]
    public void Every_notice_key_is_in_one_list()
    {
        var parts = new[] { TextKey.FailureCode, TextKey.FailureNativeCode, TextKey.FailureHttp };
        foreach (var key in Enum.GetValues<TextKey>().Except(parts).Select(key => key.ToString()))
        {
            if (key.StartsWith("Info", StringComparison.Ordinal)) Assert.True(NoticeKeys.Informs(key), key);
            if (key.StartsWith("Fail", StringComparison.Ordinal)) Assert.True(NoticeKeys.NotSynced(key), key);
            Assert.False(NoticeKeys.Informs(key) && NoticeKeys.NotSynced(key), key);
        }
    }
}
