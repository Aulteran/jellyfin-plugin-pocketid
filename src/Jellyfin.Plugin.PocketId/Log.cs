using Jellyfin.Plugin.PocketId.State;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.PocketId;

/// <summary>
/// Every message the plugin writes to Jellyfin's log. Keep them here, so that it is easy to see that
/// none holds a token, code, secret, claim or name of a person.
/// </summary>
internal static partial class Log
{
    [LoggerMessage(53, LogLevel.Warning, "The Pocket ID login presentation was edited in Jellyfin branding and was left unchanged")]
    public static partial void LoginPresentationEdited(ILogger logger);

    [LoggerMessage(54, LogLevel.Warning, "Could not update the Pocket ID login presentation in Jellyfin branding")]
    public static partial void LoginPresentationFailed(ILogger logger);

    [LoggerMessage(1, LogLevel.Error, "The Pocket ID plugin is off because {File} cannot be used: {Condition}. See docs/ARCHITECTURE.md")]
    public static partial void StoreUnavailable(ILogger logger, string file, StoreCondition condition);

    [LoggerMessage(2, LogLevel.Information, "The Pocket ID settings were changed")]
    public static partial void SettingsChanged(ILogger logger);

    [LoggerMessage(3, LogLevel.Error, "Could not tidy up Pocket ID accounts after the restart")]
    public static partial void RecoveryFailed(ILogger logger, Exception exception);

    [LoggerMessage(4, LogLevel.Warning, "This plugin was tested with Jellyfin up to {Tested}, and this is {Running}. Check that signing in still works, and look for a newer version of the plugin")]
    public static partial void JellyfinNotTested(ILogger logger, Version tested, Version running);

    [LoggerMessage(10, LogLevel.Information, "Jellyfin user {UserId} signed in with Pocket ID")]
    public static partial void SignedIn(ILogger logger, Guid userId);

    [LoggerMessage(11, LogLevel.Warning, "Pocket ID sign-in refused: {Reason} (at most one line a minute for each reason)")]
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

    [LoggerMessage(45, LogLevel.Information, "Jellyfin user {UserId} was signed out everywhere, because the link was removed")]
    public static partial void UnlinkedSignedOut(ILogger logger, Guid userId);

    [LoggerMessage(46, LogLevel.Error, "Could not end every session of Jellyfin user {UserId}, whose link was removed. It is tried again at the next sync")]
    public static partial void EndingFailed(ILogger logger, Guid userId, Exception exception);

    [LoggerMessage(47, LogLevel.Information, "A session of Jellyfin user {UserId} came back after it was ended, and was ended again")]
    public static partial void EndedAgain(ILogger logger, Guid userId);

    [LoggerMessage(48, LogLevel.Error, "Could not check that the ended sessions of Jellyfin user {UserId} stayed ended")]
    public static partial void EndingAgainFailed(ILogger logger, Guid userId, Exception exception);

    [LoggerMessage(49, LogLevel.Warning, "Too many sessions ended at once to check later that those of Jellyfin user {UserId} stay ended")]
    public static partial void TooManyToCheck(ILogger logger, Guid userId);

    [LoggerMessage(24, LogLevel.Warning, "The linked Jellyfin user {UserId} no longer exists; its link was removed")]
    public static partial void LinkedUserGone(ILogger logger, Guid userId);

    [LoggerMessage(25, LogLevel.Warning, "Someone from Pocket ID has to wait for an administrator: {Reason}")]
    public static partial void Waiting(ILogger logger, WaitingReason reason);

    [LoggerMessage(26, LogLevel.Warning, "The unfinished Jellyfin user {UserId} is not needed any more. It is disabled and can be deleted by hand")]
    public static partial void SetupAbandoned(ILogger logger, Guid userId);

    [LoggerMessage(30, LogLevel.Information, "Jellyfin user {UserId} was signed out everywhere and is disabled: access in Pocket ID is {Access}")]
    public static partial void Closed(ILogger logger, Guid userId, AccessState access);

    [LoggerMessage(31, LogLevel.Warning, "Jellyfin administrator {UserId} lost access in Pocket ID. They were signed out everywhere, but the account is still enabled")]
    public static partial void AdminKept(ILogger logger, Guid userId);

    [LoggerMessage(32, LogLevel.Warning, "Jellyfin user {UserId} may have been disabled by hand while the plugin was not running, so the plugin will not enable it")]
    public static partial void MaybeDisabledByHand(ILogger logger, Guid userId);

    [LoggerMessage(33, LogLevel.Error, "Could not finish taking access away from an account. It is tried again at the next sync")]
    public static partial void EnforceFailed(ILogger logger, Exception exception);

    [LoggerMessage(34, LogLevel.Error, "Could not look at accounts before or after a change in Jellyfin")]
    public static partial void ObserveFailed(ILogger logger, Exception exception);

    [LoggerMessage(35, LogLevel.Information, "Jellyfin user {UserId} was signed out everywhere, as Pocket ID asked")]
    public static partial void SignedOutEverywhere(ILogger logger, Guid userId);

    [LoggerMessage(36, LogLevel.Information, "Jellyfin user {UserId} signed out at Pocket ID, which ended {Count} session(s) here")]
    public static partial void SignedOutSession(ILogger logger, Guid userId, int count);

    [LoggerMessage(37, LogLevel.Warning, "A logout request was refused: {Reason}. More in the next minute are not logged")]
    public static partial void LogoutRefused(ILogger logger, string reason);

    [LoggerMessage(38, LogLevel.Error, "A logout request failed. Pocket ID will try again")]
    public static partial void LogoutFailed(ILogger logger, Exception exception);

    [LoggerMessage(40, LogLevel.Information, "A new SCIM token was made. An older one no longer works")]
    public static partial void ScimTokenCreated(ILogger logger);

    [LoggerMessage(41, LogLevel.Information, "The SCIM token was revoked. SCIM is off")]
    public static partial void ScimTokenRevoked(ILogger logger);

    [LoggerMessage(42, LogLevel.Warning, "A SCIM request without the right token was refused")]
    public static partial void ScimUnauthorized(ILogger logger);

    [LoggerMessage(43, LogLevel.Warning, "SCIM problem: {Problem}, status {Status}")]
    public static partial void ScimRefused(ILogger logger, ScimProblem problem, int status);

    [LoggerMessage(44, LogLevel.Error, "A SCIM request failed")]
    public static partial void ScimFailed(ILogger logger, Exception exception);

    [LoggerMessage(50, LogLevel.Information, "The password setting was changed to {Mode}")]
    public static partial void PasswordModeChanged(ILogger logger, PasswordMode mode);

    [LoggerMessage(51, LogLevel.Error, "Could not make the password of Jellyfin user {UserId} fit the setting. It is tried again")]
    public static partial void PasswordFailed(ILogger logger, Guid userId, Exception exception);

    [LoggerMessage(52, LogLevel.Warning, "A change of the recovery administrator was stopped: while passwords are refused, only they can use one")]
    public static partial void RecoveryAdminProtected(ILogger logger);

    [LoggerMessage(60, LogLevel.Information, "Jellyfin user {UserId} got the picture from Pocket ID")]
    public static partial void PictureSet(ILogger logger, Guid userId);

    [LoggerMessage(61, LogLevel.Warning, "The Pocket ID picture of Jellyfin user {UserId} was not used: {Reason}. The next sign-in tries again")]
    public static partial void PictureSkipped(ILogger logger, Guid userId, string reason);
}
