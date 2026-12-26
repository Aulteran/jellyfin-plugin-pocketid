using System.Reflection;
using Jellyfin.Plugin.PocketId.Admin;
using Jellyfin.Plugin.PocketId.Scim;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace Jellyfin.Plugin.PocketId.Tests;

/// <summary>In Jellyfin an action without an authorization attribute is open to everyone.</summary>
public sealed class ControllerRulesTests
{
    private static readonly List<TypeInfo> Controllers = FindControllers();

    private static readonly List<MethodInfo> Actions =
    [
        .. Controllers.SelectMany(c => c.GetMethods(BindingFlags.Instance | BindingFlags.Public))
            .Where(m => m.DeclaringType!.Assembly == typeof(Plugin).Assembly && !m.IsSpecialName
                && m.GetCustomAttribute<NonActionAttribute>() is null),
    ];

    [Fact]
    public void Every_action_says_who_may_use_it()
    {
        Assert.NotEmpty(Actions);
        Assert.All(Actions, a => Assert.True(
            a.GetCustomAttributes(inherit: false).Count(x => x is IAuthorizeData or IAllowAnonymous) == 1,
            $"{a.DeclaringType!.Name}.{a.Name} needs exactly one of [Authorize] and [AllowAnonymous]."));
    }

    [Fact]
    public void No_controller_is_open_as_a_whole() =>
        Assert.All(Controllers, c => Assert.DoesNotContain(c.GetCustomAttributes(inherit: true), a => a is IAllowAnonymous));

    [Fact]
    public void Only_these_actions_are_open_to_everyone() => Assert.Equal(
        ["LogoutController.Logout", "SignInController.Approve", "SignInController.Callback", "SignInController.Complete", "SignInController.Start", "SignInController.Styles", "SignInController.Wait"],
        Actions.Where(a => a.GetCustomAttributes().Any(x => x is IAllowAnonymous))
            .Where(a => a.DeclaringType!.GetCustomAttribute<ScimTokenAttribute>() is null)
            .Select(a => $"{a.DeclaringType!.Name}.{a.Name}").Order());

    [Fact]
    public void Every_SCIM_action_needs_the_token()
    {
        var scim = Actions.Where(a => a.DeclaringType!.Namespace == typeof(ScimController).Namespace).ToList();
        Assert.Equal(10, scim.Count);
        Assert.All(scim, a => Assert.NotNull(a.DeclaringType!.GetCustomAttribute<ScimTokenAttribute>()));
    }

    [Fact]
    public void Every_admin_action_needs_a_Jellyfin_administrator()
    {
        var admin = Actions.Where(a => a.DeclaringType!.Namespace == typeof(AdminController).Namespace).ToList();
        Assert.NotEmpty(admin);
        Assert.All(admin, a => Assert.Equal(Policies.RequiresElevation, a.GetCustomAttribute<AuthorizeAttribute>()?.Policy));
    }

    /// <summary>Finds them the way ASP.NET Core does, so none can be missed.</summary>
    private static List<TypeInfo> FindControllers()
    {
        var parts = new ApplicationPartManager();
        parts.ApplicationParts.Add(new AssemblyPart(typeof(Plugin).Assembly));
        parts.FeatureProviders.Add(new ControllerFeatureProvider());
        var feature = new ControllerFeature();
        parts.PopulateFeature(feature);
        return [.. feature.Controllers];
    }
}
