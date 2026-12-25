namespace Jellyfin.Plugin.PocketId.State;

/// <summary>The last picture that the plugin gave an account. It shows whether Pocket ID has a new one since.</summary>
/// <param name="UserId">The Jellyfin user ID.</param>
/// <param name="Hash">The hash of the picture.</param>
public sealed record PluginPicture(Guid UserId, string Hash);
