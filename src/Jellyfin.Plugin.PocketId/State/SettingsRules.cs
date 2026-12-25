using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.PocketId.State;

/// <summary>What an administrator typed.</summary>
/// <param name="PublicUrl">The address people open Jellyfin at.</param>
/// <param name="IssuerUrl">Pocket ID's address.</param>
/// <param name="ClientId">The OIDC client ID.</param>
/// <param name="ClientSecret">The OIDC client secret, or null to keep the stored one.</param>
/// <param name="GroupName">The Pocket ID group.</param>
/// <param name="RecoveryAdminId">The recovery administrator, or null to keep the stored one.</param>
/// <param name="ScimGroupId">The group's ID in Pocket ID, empty for none, or null to keep the stored one.</param>
public sealed record SettingsInput(
    string? PublicUrl,
    string? IssuerUrl,
    string? ClientId,
    string? ClientSecret,
    string? GroupName,
    Guid? RecoveryAdminId,
    string? ScimGroupId = null)
{
    /// <summary>Leaves the secret out.</summary>
    /// <returns>The type name.</returns>
    public override string ToString() => nameof(SettingsInput);
}

/// <summary>Checks settings. The messages never repeat what was typed.</summary>
public static partial class SettingsRules
{
    /// <summary>Checks and tidies settings.</summary>
    /// <param name="input">What the administrator typed.</param>
    /// <param name="stored">The settings in use, if any.</param>
    /// <param name="settings">The settings to store.</param>
    /// <param name="problems">What is wrong, by field name.</param>
    /// <returns>Whether the settings are valid. The recovery administrator is checked elsewhere.</returns>
    public static bool TryCreate(
        SettingsInput input,
        PocketIdSettings? stored,
        [NotNullWhen(true)] out PocketIdSettings? settings,
        out Dictionary<string, string> problems)
    {
        problems = [];
        var publicUrl = CheckUrl(input.PublicUrl, "publicUrl", problems);
        var issuerUrl = CheckUrl(input.IssuerUrl, "issuerUrl", problems);
        if (input.ClientId is null || !ClientIdPattern().IsMatch(input.ClientId))
        {
            problems["clientId"] = "Enter the client ID from Pocket ID.";
        }

        // Without this, someone with an administrator's session could send the secret to their own server.
        var secret = input.ClientSecret;
        if (secret is null && stored is not null && stored.IssuerUrl == issuerUrl && stored.ClientId == input.ClientId)
        {
            secret = stored.ClientSecret;
        }

        if (!IsPlainText(secret, 1024))
        {
            problems["clientSecret"] = "Enter the client secret. It is needed again when the issuer or client ID changes.";
        }

        if (!IsPlainText(input.GroupName, 255))
        {
            problems["groupName"] = "Enter the group's name exactly as in Pocket ID, without spaces around it.";
        }

        var groupId = input.ScimGroupId ?? stored?.ScimGroupId;
        if (string.IsNullOrEmpty(groupId))
        {
            groupId = null;
        }
        else if (!IsResourceId(groupId))
        {
            problems["scimGroupId"] = "Enter the group's ID, which is at the end of the group's address in Pocket ID.";
        }

        settings = problems.Count > 0 ? null : new PocketIdSettings
        {
            PublicUrl = publicUrl!,
            IssuerUrl = issuerUrl!,
            ClientId = input.ClientId!,
            ClientSecret = secret!,
            GroupName = input.GroupName!,
            // It can be replaced but not cleared: without one, the old one could be linked.
            RecoveryAdminId = input.RecoveryAdminId ?? stored?.RecoveryAdminId,
            ScimGroupId = groupId,
        };
        return settings is not null;
    }

    /// <summary>Checks Pocket ID's address alone.</summary>
    /// <param name="value">What the administrator typed.</param>
    /// <param name="problems">What is wrong, by field name.</param>
    /// <returns>The tidied address, or null.</returns>
    public static string? CheckIssuerUrl(string? value, out Dictionary<string, string> problems)
    {
        problems = [];
        return CheckUrl(value, "issuerUrl", problems);
    }

    /// <summary>Checks a Pocket ID user or group ID that is used in SCIM addresses. Pocket ID uses UUIDs.</summary>
    /// <param name="id">The ID.</param>
    /// <returns>Whether it can be used.</returns>
    public static bool IsResourceId(string? id) => id is not null && ResourceIdPattern().IsMatch(id);

    private static string? CheckUrl(string? value, string field, Dictionary<string, string> problems)
    {
        if (value is null || value.Length > 1024 || !Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("https" or "http"))
        {
            problems[field] = "Enter a full address, such as https://example.com.";
            return null;
        }

        if (uri.Scheme == "http" && uri.Host is not ("localhost" or "127.0.0.1"))
        {
            problems[field] = "Use https. Plain http is allowed only for localhost and 127.0.0.1.";
            return null;
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        if (uri.UserInfo.Length > 0 || value.AsSpan().IndexOfAny('?', '#', '\\') >= 0 || !Ascii.IsValid(uri.Host)
            || !PathPattern().IsMatch(path))
        {
            problems[field] = "Use only a host, an optional port and a simple path.";
            return null;
        }

        return uri.GetLeftPart(UriPartial.Authority) + path;
    }

    private static bool IsPlainText([NotNullWhen(true)] string? value, int limit) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= limit && value == value.Trim() && !value.Any(char.IsControl);

    [GeneratedRegex(@"\A[\x21-\x7E]{1,512}\z")]
    private static partial Regex ClientIdPattern();

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,127}\z")]
    private static partial Regex ResourceIdPattern();

    [GeneratedRegex(@"\A(/[A-Za-z0-9._~-]+)*\z")]
    private static partial Regex PathPattern();
}
