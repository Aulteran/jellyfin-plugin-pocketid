using Jellyfin.Plugin.PocketId.State;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PocketId;

/// <summary>
/// Every message the plugin writes to Jellyfin's log. Keep them here, so that it is easy to see that
/// none holds a token, code, secret, claim or name of a person.
/// </summary>
internal static partial class Log
{
    [LoggerMessage(1, LogLevel.Error, "The Pocket ID plugin is off because {File} cannot be used: {Condition}. See docs/ARCHITECTURE.md")]
    public static partial void StoreUnavailable(ILogger logger, string file, StoreCondition condition);

    [LoggerMessage(2, LogLevel.Information, "The Pocket ID settings were changed")]
    public static partial void SettingsChanged(ILogger logger);

    [LoggerMessage(3, LogLevel.Error, "Could not tidy up Pocket ID accounts after the restart")]
    public static partial void RecoveryFailed(ILogger logger, Exception exception);

    [LoggerMessage(10, LogLevel.Information, "Jellyfin user {UserId} signed in with Pocket ID")]
    public static partial void SignedIn(ILogger logger, Guid userId);

    [LoggerMessage(11, LogLevel.Warning, "Pocket ID sign-in refused: {Reason}")]
    public static partial void Refused(ILogger logger, string reason);

    [LoggerMessage(12, LogLevel.Error, "Pocket ID sign-in failed")]
    public static partial void Failed(ILogger logger, Exception exception);

    [LoggerMessage(20, LogLevel.Information, "Created Jellyfin user {UserId} for a Pocket ID user")]
    public static partial void Created(ILogger logger, Guid userId);

    [LoggerMessage(21, LogLevel.Information, "Enabled Jellyfin user {UserId} again: access is back in Pocket ID")]
    public static partial void EnabledAgain(ILogger logger, Guid userId);

    [LoggerMessage(22, LogLevel.Information, "Linked Jellyfin user {UserId} to a Pocket ID user")]
    public static partial void Linked(ILogger logger, Guid userId);

    [LoggerMessage(23, LogLevel.Information, "Unlinked Jellyfin user {UserId}")]
    public static partial void Unlinked(ILogger logger, Guid userId);

    [LoggerMessage(24, LogLevel.Warning, "The linked Jellyfin user {UserId} no longer exists; its link was removed")]
    public static partial void LinkedUserGone(ILogger logger, Guid userId);

    [LoggerMessage(25, LogLevel.Warning, "Someone from Pocket ID has to wait for an administrator: {Reason}")]
    public static partial void Waiting(ILogger logger, WaitingReason reason);

    [LoggerMessage(26, LogLevel.Warning, "The unfinished Jellyfin user {UserId} is not needed any more. It is disabled and can be deleted by hand")]
    public static partial void SetupAbandoned(ILogger logger, Guid userId);
}
