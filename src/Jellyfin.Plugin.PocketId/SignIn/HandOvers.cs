using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Jellyfin.Plugin.PocketId.Accounts;

namespace Jellyfin.Plugin.PocketId.SignIn;

/// <summary>How far a hand-over from a browser to an app has come.</summary>
public enum HandOverState
{
    /// <summary>Nobody has answered in the browser yet.</summary>
    Waiting,

    /// <summary>Somebody approved it, and the app has not fetched its ticket yet.</summary>
    Approved,

    /// <summary>Somebody cancelled it in the browser.</summary>
    Cancelled,

    /// <summary>Somebody chose the wrong number in the browser.</summary>
    WrongNumber,

    /// <summary>The app has its ticket, or there is no such request any more.</summary>
    Over,
}

/// <summary>Who approved a hand-over.</summary>
/// <param name="Identity">The person.</param>
/// <param name="UserId">The Jellyfin user.</param>
public sealed record Approval(PocketIdIdentity Identity, Guid UserId);

/// <summary>A question to the person in the browser that they have not answered yet.</summary>
/// <param name="Request">What the app asked for.</param>
/// <param name="Approval">Who signed in at the browser.</param>
/// <param name="Browser">The hash of the cookie of that browser.</param>
/// <param name="NeedsNumber">Whether they have to choose the number of the app, because it is on another network.</param>
public sealed record Confirmation(HandOver Request, Approval Approval, string Browser, bool NeedsNumber);

/// <summary>
/// An app that cannot use passkeys waits for somebody to sign in in a browser. It gets one answer, and only one
/// approval ever counts.
/// </summary>
/// <param name="time">The clock.</param>
/// <param name="app">Where the app asked from.</param>
/// <param name="returnUrl">Where the app goes afterwards.</param>
/// <param name="apple">Whether the app is on an Apple device.</param>
public sealed class HandOver(TimeProvider time, IPAddress app, string returnUrl, bool apple = false)
{
    /// <summary>How long a person has to sign in and answer, and the app to fetch the answer.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly Lock _lock = new();
    private readonly DateTimeOffset _expires = time.GetUtcNow() + Lifetime;
    private HandOverState _state;
    private Approval? _approval;

    /// <summary>Gets the number that the app shows.</summary>
    public int Number { get; } = NewNumber();

    /// <summary>Gets where the app goes afterwards.</summary>
    public string ReturnUrl => returnUrl;

    /// <summary>Gets a value indicating whether the app is on an Apple device, where people return to it another way.</summary>
    public bool IsForApple => apple;

    /// <summary>Gets a value indicating whether it can still be answered.</summary>
    public bool IsWaiting
    {
        get
        {
            lock (_lock)
            {
                return _state == HandOverState.Waiting && _expires > time.GetUtcNow();
            }
        }
    }

    /// <summary>Makes a number of two digits.</summary>
    /// <returns>A number from 10 to 99.</returns>
    public static int NewNumber() => RandomNumberGenerator.GetInt32(10, 100);

    /// <summary>Makes the part of an address that stands for one network: all of IPv4, the first 64 bits of IPv6.</summary>
    /// <param name="address">The address.</param>
    /// <returns>The network. The two kinds of address are never the same one.</returns>
    public static string Network(IPAddress address)
    {
        var plain = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return plain.AddressFamily == AddressFamily.InterNetworkV6
            ? Convert.ToHexString(plain.GetAddressBytes(), 0, 8)
            : plain.ToString();
    }

    /// <summary>Says whether a browser is on the network the app is on.</summary>
    /// <param name="browser">Where the browser is.</param>
    /// <returns>Whether it is.</returns>
    public bool IsOnNetworkOf(IPAddress browser) => Network(app) == Network(browser);

    /// <summary>Answers it, if nobody has and it is not too old.</summary>
    /// <param name="answer">The answer.</param>
    /// <param name="approval">Who approved it, for <see cref="HandOverState.Approved"/>.</param>
    /// <returns>Whether this answer counts.</returns>
    public bool TryAnswer(HandOverState answer, Approval? approval)
    {
        lock (_lock)
        {
            if (!IsWaiting)
            {
                return false;
            }

            (_state, _approval) = (answer, approval);
            return true;
        }
    }

    /// <summary>Tells the app how far it has come. An approval is given out once.</summary>
    /// <returns>The state, and the approval if this is the one time.</returns>
    public (HandOverState State, Approval? Approval) Collect()
    {
        lock (_lock)
        {
            var result = (_state, _approval);
            if (_state == HandOverState.Approved)
            {
                (_state, _approval) = (HandOverState.Over, null);
            }

            return result;
        }
    }
}

/// <summary>
/// The apps that wait. Each can be found with the ID in its link and, separately, with the secret that only the app
/// has, so that the link alone says nothing about how far it has come. Anybody can make one, so one network keeps only so many.
/// </summary>
/// <param name="time">The clock.</param>
/// <param name="capacity">The most to keep.</param>
/// <param name="perNetwork">The most to keep for one network.</param>
public sealed class HandOvers(TimeProvider time, int capacity, int perNetwork)
{
    private readonly Lock _lock = new();

    // Filled together and with the same limits, so both forget the same ones.
    private readonly PendingStore<HandOver> _byId = new(time, HandOver.Lifetime, capacity, perNetwork);
    private readonly PendingStore<HandOver> _byWaiter = new(time, HandOver.Lifetime, capacity, perNetwork);

    /// <summary>Keeps a request.</summary>
    /// <param name="id">The ID for the link.</param>
    /// <param name="waiter">The secret for the app.</param>
    /// <param name="app">Where the app asked from.</param>
    /// <param name="returnUrl">Where the app goes afterwards.</param>
    /// <param name="apple">Whether the app is on an Apple device.</param>
    /// <returns>The request.</returns>
    public HandOver Add(string id, string waiter, IPAddress app, string returnUrl, bool apple = false)
    {
        var request = new HandOver(time, app, returnUrl, apple);
        var network = HandOver.Network(app);
        lock (_lock)
        {
            _byId.Add(id, network, request);
            _byWaiter.Add(waiter, network, request);
        }

        return request;
    }

    /// <summary>Finds a request by the ID in its link.</summary>
    /// <param name="id">The ID.</param>
    /// <returns>The request, or null.</returns>
    public HandOver? Find(string? id) => _byId.Find(id);

    /// <summary>Finds a request by the secret of its app.</summary>
    /// <param name="waiter">The secret.</param>
    /// <returns>The request, or null.</returns>
    public HandOver? FindByWaiter(string? waiter) => _byWaiter.Find(waiter);
}
