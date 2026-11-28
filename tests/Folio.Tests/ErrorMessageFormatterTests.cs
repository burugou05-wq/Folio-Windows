using System.Net.Http;
using System.Net.Sockets;
using Folio.Core.Helpers;
using Xunit;

namespace Folio.Tests;

public sealed class ErrorMessageFormatterTests
{
    [Fact]
    public void FormatSyncError_TranslatesNetworkAndOAuthFailuresToJapanese()
    {
        var netEx = new HttpRequestException("No such host is known.", new SocketException());
        var formattedNet = ErrorMessageFormatter.FormatSyncError(netEx);
        Assert.Contains("ネットワークに接続できない", formattedNet);

        var tokenEx = new InvalidOperationException("invalid_grant: Token has been expired or revoked.");
        var formattedToken = ErrorMessageFormatter.FormatSyncError(tokenEx);
        Assert.Contains("認証が期限切れ", formattedToken);

        var quotaEx = new InvalidOperationException("Google Drive API エラー (HTTP 403): storageQuotaExceeded");
        var formattedQuota = ErrorMessageFormatter.FormatSyncError(quotaEx);
        Assert.Contains("空き容量が不足", formattedQuota);
    }
}
