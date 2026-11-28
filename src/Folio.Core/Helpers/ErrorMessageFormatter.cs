using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;

namespace Folio.Core.Helpers;

/// <summary>
/// Converts raw network, OAuth, and Google Drive API exceptions into clear Japanese user-facing messages.
/// </summary>
public static class ErrorMessageFormatter
{
    public static string FormatSyncError(Exception ex)
    {
        if (ex is OperationCanceledException)
        {
            return "同期処理がキャンセルされたか、応答がタイムアウトしました。";
        }

        if (HasInner<SocketException>(ex) ||
            (ex is HttpRequestException hre && hre.StatusCode is null))
        {
            return "ネットワークに接続できないか、Google サーバーへ到達できませんでした。インターネット接続を確認してからもう一度お試しください。";
        }

        var msg = ex.Message?.Trim() ?? string.Empty;
        var lower = msg.ToLowerInvariant();

        if (lower.Contains("timed out", StringComparison.Ordinal) ||
            lower.Contains("timeout", StringComparison.Ordinal) ||
            ex is TimeoutException)
        {
            return "Google サーバーとの通信がタイムアウトしました。通信環境を確認してからもう一度お試しください。";
        }

        if (lower.Contains("invalid_grant", StringComparison.Ordinal) ||
            lower.Contains("token has been expired or revoked", StringComparison.Ordinal) ||
            lower.Contains("401", StringComparison.Ordinal) ||
            lower.Contains("認証が期限切れ", StringComparison.Ordinal))
        {
            return "Google アカウントの認証が期限切れ、または無効になりました。Google Drive 同期設定から再度サインインしてください。";
        }

        if (lower.Contains("access_denied", StringComparison.Ordinal))
        {
            return "Google アカウントのアクセス許可がキャンセルまたは拒否されました。";
        }

        if (lower.Contains("invalid_client", StringComparison.Ordinal) ||
            lower.Contains("unauthorized_client", StringComparison.Ordinal))
        {
            return "Google OAuth クライアント設定が無効です。同期設定を確認してください。";
        }

        if (lower.Contains("storagequotaexceeded", StringComparison.Ordinal) ||
            lower.Contains("quota", StringComparison.Ordinal) && lower.Contains("exceeded", StringComparison.Ordinal))
        {
            return "Google ドライブの空き容量が不足しているためアップロードできません。";
        }

        if (lower.Contains("ratelimitexceeded", StringComparison.Ordinal) ||
            lower.Contains("userRateLimitExceeded", StringComparison.OrdinalIgnoreCase) ||
            lower.Contains("http 429", StringComparison.Ordinal))
        {
            return "Google Drive へのアクセスが一時的に集中しています。少し時間を置いてから再試行してください。";
        }

        if (lower.Contains("http 403", StringComparison.Ordinal))
        {
            return "Google Drive へのアクセス権限が不足しています。再度サインインして権限を許可してください。";
        }

        if (lower.Contains("http 500", StringComparison.Ordinal) ||
            lower.Contains("http 502", StringComparison.Ordinal) ||
            lower.Contains("http 503", StringComparison.Ordinal) ||
            lower.Contains("http 504", StringComparison.Ordinal))
        {
            return "Google Drive サーバー側で一時的なエラーが発生しています。しばらく待ってからもう一度お試しください。";
        }

        if (ex is JsonException)
        {
            return "Google Drive からの応答データの解析に失敗しました。";
        }

        if (string.IsNullOrWhiteSpace(msg))
        {
            return "Google Drive との同期中に不明なエラーが発生しました。";
        }

        return ContainsJapanese(msg)
            ? msg
            : $"Google Drive との通信中にエラーが発生しました（{msg}）。";
    }

    private static bool HasInner<T>(Exception? ex) where T : Exception
    {
        for (var cur = ex; cur is not null; cur = cur.InnerException)
        {
            if (cur is T) return true;
        }
        return false;
    }

    private static bool ContainsJapanese(string text)
    {
        foreach (char ch in text)
        {
            if ((ch >= '\u3040' && ch <= '\u30FF') || (ch >= '\u4E00' && ch <= '\u9FFF'))
            {
                return true;
            }
        }
        return false;
    }
}
