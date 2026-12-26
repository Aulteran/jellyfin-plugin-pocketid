using Jellyfin.Plugin.PocketId.Accounts;
using Jellyfin.Plugin.PocketId.State;

namespace Jellyfin.Plugin.PocketId.SignIn;

/// <summary>What a person sees when something is refused.</summary>
/// <param name="Status">The HTTP status.</param>
/// <param name="Code">A fixed word for scripts.</param>
/// <param name="Title">The heading.</param>
/// <param name="Message">What happened and what to do.</param>
public sealed record Refusal(int Status, string Code, string Title, string Message)
{
    /// <summary>The request is old, was used before, or came from another browser. Which one is not said.</summary>
    public static readonly Refusal Expired = new(
        400, "expired", "Please start again", "This sign-in has expired, was already used, or began in another browser.");

    /// <summary>A browser that signs in for an app: the app's request is old or was answered.</summary>
    public static readonly Refusal AppExpired = new(
        400, "expired", "Please start again", "This request has expired or was already answered. Go back to the Jellyfin app and try again.");

    /// <summary>The plugin has no settings yet.</summary>
    public static readonly Refusal NotSetUp = new(
        503, "not_set_up", "Not set up yet", "Sign-in with Pocket ID has not been set up on this server.");

    /// <summary>Something failed on the server.</summary>
    public static readonly Refusal Failed = new(
        500, "failed", "Something went wrong", "The server could not finish this. Try again, or ask the administrator to look at the server's log.");

    /// <summary>Pocket ID sent the person back with an error.</summary>
    public static readonly Refusal Declined = new(
        403, "declined", "Not signed in", "Pocket ID did not complete the sign-in.");

    /// <summary>The page is not open at the public address.</summary>
    public static readonly Refusal WrongOrigin = new(
        403, "wrong_address", "Wrong address", "Open Jellyfin at its public address and try again.");

    /// <summary>A person has to do this, not an API key.</summary>
    public static readonly Refusal NeedsUser = new(
        403, "needs_user", "Not possible", "An API key cannot be linked.");

    /// <summary>The request is incomplete.</summary>
    public static readonly Refusal BadRequest = new(
        400, "bad_request", "Not understood", "The request is incomplete.");

    /// <summary>Somebody tried too many passwords with one confirmation.</summary>
    public static readonly Refusal TooManyTries = new(
        401, "too_many_tries", "Please start again", "The password was wrong too often. Nothing was linked.");

    /// <summary>A change in Jellyfin would leave nobody who can use a password.</summary>
    public static readonly Refusal RecoveryAdminNeeded = new(
        409, "recovery_admin_needed", "Not possible", "This user is the recovery administrator, the only one who can use a password now. Choose another one, or allow passwords, first.");

    /// <summary>Somebody edited the login button, so it is not the plugin's to change.</summary>
    public static readonly Refusal ButtonEdited = new(
        409, "button_edited", "Changed by hand", "Somebody changed the button in Jellyfin's login text, so the plugin leaves it alone. Remove it there first, under Dashboard, Branding.");

    /// <summary>Explains an exception.</summary>
    /// <param name="exception">The exception.</param>
    /// <returns>The refusal, or null if it is not an expected one.</returns>
    public static Refusal? From(Exception exception) => exception switch
    {
        StoreUnavailableException => new(
            503, "unavailable", "Sign-in is off", "The server's Pocket ID data cannot be read. Ask the administrator to look at the server's log."),
        PocketIdSignInException { Failure: SignInFailure.NotInGroup } => new(
            403, "not_in_group", "No access", "Your Pocket ID account does not have access to Jellyfin. Ask the administrator for access."),
        PocketIdSignInException { Failure: SignInFailure.Unreachable } => new(
            502, "pocket_id_unreachable", "Pocket ID is not available", "Jellyfin could not reach Pocket ID. Try again in a moment."),
        PocketIdSignInException => new(
            403, "not_trusted", "Not signed in", "Jellyfin could not confirm the answer from Pocket ID. Please start again."),
        SignInRefusedException refused => From(refused.Refusal),
        AccountProblemException problem => From(problem.Problem),
        Admin.LoginButtonEditedException => ButtonEdited,
        _ => null,
    };

    private static Refusal From(SignInRefusal refusal) => refusal switch
    {
        SignInRefusal.AccountDisabled => From(AccountProblem.AccountDisabled),
        SignInRefusal.RemoteAccess => new(
            403, "remote_access", "Not from here", "Your Jellyfin account cannot be used from outside the local network."),
        SignInRefusal.Password => From(AccountProblem.PasswordNotUsable),
        SignInRefusal.Schedule => new(
            403, "schedule", "Not at this time", "Your Jellyfin account cannot be used at this time."),
        _ => new(
            403, "session_not_allowed", "No more sessions", "Jellyfin does not allow another session for your account, or not on this device."),
    };

    private static Refusal From(AccountProblem problem) => problem switch
    {
        AccountProblem.Waiting => new(
            409, "waiting", "An administrator has to help", "Your username is already used by another Jellyfin account, or Jellyfin does not allow it. Nothing was changed. Ask the administrator. If the other account is yours, they can link the two."),
        AccountProblem.AccountDisabled => new(
            403, "account_disabled", "Account disabled", "Your Jellyfin account is disabled. Ask the administrator."),
        AccountProblem.UserNotFound => new(
            404, "user_not_found", "Not found", "There is no such Jellyfin user."),
        AccountProblem.UserAlreadyLinked => new(
            409, "user_already_linked", "Already linked", "This Jellyfin account is already linked to a Pocket ID account."),
        AccountProblem.PersonAlreadyLinked => new(
            409, "person_already_linked", "Already linked", "This Pocket ID account is already linked to a Jellyfin account."),
        AccountProblem.RecoveryAdmin => new(
            409, "recovery_admin", "Not possible", "The recovery administrator cannot be linked."),
        AccountProblem.NoRecoveryAdmin => new(
            409, "no_recovery_admin", "Not possible", "Choose a recovery administrator first. Otherwise nobody could sign in if Pocket ID stopped working."),
        AccountProblem.NotSuitableForRecovery => new(
            400, "not_suitable_for_recovery", "Not possible", "The recovery administrator must be an enabled Jellyfin administrator with a Jellyfin password and without a link."),
        AccountProblem.NotFound => new(
            404, "not_found", "Not found", "There is no such entry."),
        AccountProblem.PasswordNotUsable => new(
            403, "password_not_usable", "An administrator has to help", "To link your own account you need its Jellyfin password, and this account has none that can be used. Ask the administrator to link the two."),
        AccountProblem.PasswordNeeded => new(
            400, "password_needed", "Password needed", "Enter the password of your Jellyfin account."),
        AccountProblem.WrongPassword => new(
            401, "wrong_password", "Wrong password", "This is not the password of your Jellyfin account."),
        AccountProblem.UsernameNotUsable => new(
            409, "username_not_usable", "Not possible", "This username is taken or Jellyfin does not allow it."),
        _ => new(
            409, "access_changed", "Please start again", "Something about your account changed during the sign-in."),
    };
}
