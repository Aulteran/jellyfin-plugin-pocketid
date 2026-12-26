using System.Text.Encodings.Web;
using Jellyfin.Plugin.PocketId.State;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.PocketId.SignIn;

/// <summary>The few pages people see. Everything in them is encoded, and only our own script and style can run.</summary>
public static class Pages
{
    private const string Style = """
        body{margin:0;min-height:100vh;display:grid;place-items:center;background:#101010;color:#ddd;font:16px/1.5 system-ui,sans-serif}
        main{max-width:26rem;padding:2rem;text-align:center}h1{font-size:1.4rem;color:#fff}
        a,button{display:inline-block;margin:.5rem;padding:.7rem 1.4rem;border:0;border-radius:.3rem;background:#00a4dc;color:#000;font:inherit;text-decoration:none;cursor:pointer}
        a.plain{background:#333;color:#fff}
        form{margin:1.5rem 0;text-align:left}label{display:block;margin:1rem 0 .3rem}form button{display:block;width:100%;margin:1rem 0 0}button:disabled{opacity:.6}
        input{box-sizing:border-box;width:100%;padding:.7rem;border:1px solid #777;border-radius:.3rem;background:#222;color:#fff;font:inherit}
        input[readonly]{border-color:#333;color:#bbb}#problem{margin:.5rem 0 0;color:#ff9b91}
        [hidden]{display:none!important}button.plain{background:#333;color:#fff}.number{margin:.5rem 0;font-size:3.5rem;font-weight:700;line-height:1.2;color:#fff}
        form.approve{text-align:center}#app a{display:block;margin:1rem 0;-webkit-touch-callout:none}a.quiet{display:block;margin:1rem 0 0;background:none;color:#00a4dc;font-size:.85rem;text-decoration:underline}
        """;

    /// <summary>
    /// Stores the session the way the web client of Jellyfin 12.0 does, so that the client finds it when
    /// it loads: the list in jellyfin_credentials, found by the address before "/web". The client
    /// throws the token away on load if enableAutoLogin is "false".
    /// </summary>
    private const string Script = """
        (() => {
          const main = document.querySelector('main'), data = main.dataset, form = main.querySelector('form');
          const password = document.getElementById('password'), problem = document.getElementById('problem');
          const app = document.getElementById('app');
          const show = (title, text) => {
            main.querySelector('h1').textContent = title;
            main.querySelector('p').textContent = text;
            if (form) form.remove();
            if (app) app.remove();
            const next = document.getElementById('next');
            if (next) next.hidden = false;
          };
          const post = (path, body) => fetch(data.base + path, {
            method: 'POST', credentials: 'same-origin', cache: 'no-store',
            headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body)
          });
          const browser = () => {
            const names = [['Edg/', 'Edge Chromium'], ['OPR/', 'Opera'], ['Firefox/', 'Firefox'], ['Chrome/', 'Chrome'], ['Safari/', 'Safari']];
            return (names.find(n => navigator.userAgent.includes(n[0])) || [0, 'Web Browser'])[1];
          };
          const device = () => {
            let id = localStorage.getItem('_deviceId2');
            if (!id) {
              id = [...crypto.getRandomValues(new Uint8Array(16))].map(b => b.toString(16).padStart(2, '0')).join('');
              localStorage.setItem('_deviceId2', id);
            }
            return id;
          };
          const store = session => {
            let saved;
            try { saved = JSON.parse(localStorage.getItem('jellyfin_credentials')); } catch { saved = null; }
            if (!saved || typeof saved !== 'object') saved = {};
            const servers = Array.isArray(saved.Servers) ? saved.Servers : [];
            let server = servers.find(s => s && s.Id === session.serverId);
            if (!server) servers.push(server = { Id: session.serverId });
            Object.assign(server, {
              ManualAddress: data.base, manualAddressOnly: true, LastConnectionMode: 2,
              DateLastAccessed: Date.now(), UserId: session.userId, AccessToken: session.accessToken
            });
            saved.Servers = servers;
            localStorage.setItem('jellyfin_credentials', JSON.stringify(saved));
            localStorage.setItem('enableAutoLogin', 'true');
          };
          const tryAgain = text => {
            problem.textContent = text;
            password.value = '';
            password.setAttribute('aria-invalid', 'true');
            form.querySelector('button').disabled = false;
            password.focus();
          };
          const complete = async () => {
            try {
              const response = await post('/PocketId/complete',
                { ticket: data.ticket, deviceId: device(), deviceName: browser(), password: form ? password.value : undefined });
              const answer = await response.json();
              if (form && ['wrong_password', 'password_needed'].includes(answer.error)) return tryAgain(answer.message);
              if (!response.ok) return show(answer.title, answer.message);
              if (answer.accessToken) store(answer);
              location.replace(answer.returnUrl);
            } catch {
              show('Something went wrong', 'Your browser could not finish this. Please start again.');
            }
          };
          // In an app: asks until somebody has answered in the browser. An Android WebView that has passkeys signs in itself.
          const wait = () => {
            if (data.apple === undefined) {
              if (window.PublicKeyCredential) return location.replace(data.direct);
            } else {
              // Of the apps on Apple devices, only Jellyfin's own says how to open a window on top of itself. A link would
              // load over this page. It may offer passkeys there that it cannot use, so that is not asked.
              const shell = window.NativeShell;
              if (!window.ExpoAppInfo || typeof shell?.openUrl !== 'function') return location.replace(data.direct);
              let opened = 0;
              const link = app.querySelector('a');
              link.addEventListener('click', event => {
                event.preventDefault();
                if (Date.now() - opened < 1000) return;
                opened = Date.now();
                shell.openUrl(link.href, '_blank');
              });
            }

            app.hidden = false;
            // A little longer than the server keeps the request, for when it cannot be reached.
            const until = Date.now() + 330000;
            let timer, asking = false, over = false;
            const stop = () => { over = true; clearInterval(timer); };
            const ask = async () => {
              if (over || asking) return;
              asking = true;
              try {
                const answer = await (await post('/PocketId/handover/wait', {})).json();
                if (answer.state === 'approved') {
                  stop();
                  app.remove();
                  data.ticket = answer.ticket;
                  await complete();
                } else if (answer.state !== 'waiting') {
                  stop();
                  show(answer.title, answer.message);
                }
              } catch {
                if (Date.now() > until) {
                  stop();
                  show('Please start again', 'This request has expired.');
                }
              }
              asking = false;
            };
            timer = setInterval(ask, 2000);
            document.addEventListener('visibilitychange', ask);
            addEventListener('focus', ask);
            addEventListener('pageshow', ask);
            ask();
          };
          // In the browser: the answer to whether the app may sign in.
          const decide = async button => {
            form.querySelectorAll('button').forEach(b => { b.disabled = true; });
            try {
              const response = await post('/PocketId/handover/approve',
                { ticket: data.ticket, number: Number(button.dataset.number) || null, cancel: 'cancel' in button.dataset });
              const answer = await response.json();
              show(answer.title, answer.message);
              // Browsers close only some pages this way, so the page also says what to do.
              if (answer.state === 'approved') window.close();
            } catch {
              show('Something went wrong', 'Your browser could not finish this. Please start again in the Jellyfin app.');
            }
          };
          if (data.direct) return wait();
          history.replaceState(null, '', data.base + '/PocketId/callback');
          if (form && form.className === 'approve') form.addEventListener('click', event => {
            const button = event.target.closest('button');
            if (button && !button.disabled) decide(button);
          });
          else if (form) form.addEventListener('submit', event => {
            event.preventDefault();
            const button = form.querySelector('button');
            if (button.disabled) return;
            button.disabled = true;
            problem.textContent = '';
            complete();
          });
          else complete();
        })();
        """;

    /// <summary>Makes a page that exchanges the ticket at once.</summary>
    /// <param name="response">The response, for its headers.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="ticket">The ticket.</param>
    /// <returns>The page.</returns>
    public static ContentResult SigningIn(HttpResponse response, PocketIdSettings settings, string ticket) => Page(
        response,
        200,
        settings,
        ticket,
        "Signing you in",
        "One moment.",
        $"""<a id="next" hidden href="{Encode(settings.PublicUrl)}/PocketId/start">Start again</a>""");

    /// <summary>
    /// Makes a page that asks the person to confirm which two accounts will be linked, with the password of the one in Jellyfin.
    /// The fields have no names, so not even a browser without scripts could put the password in an address.
    /// </summary>
    /// <param name="response">The response, for its headers.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="ticket">The ticket.</param>
    /// <param name="pocketIdName">The Pocket ID username.</param>
    /// <param name="jellyfinName">The Jellyfin username.</param>
    /// <returns>The page.</returns>
    public static ContentResult ConfirmLink(
        HttpResponse response, PocketIdSettings settings, string ticket, string pocketIdName, string jellyfinName) => Page(
        response,
        200,
        settings,
        ticket,
        "Link these accounts?",
        $"Pocket ID account “{pocketIdName}” will be able to sign in as Jellyfin user “{jellyfinName}”. Continue only if both are yours.",
        $"""
            <form method="post"><label for="username">Jellyfin username</label><input id="username" type="text" autocomplete="username" readonly value="{Encode(jellyfinName)}">
            <label for="password">Jellyfin password</label><input id="password" type="password" autocomplete="current-password" required aria-describedby="problem">
            <p id="problem" role="alert"></p><button type="submit">Link accounts</button></form><a id="next" class="plain" href="{Encode(settings.PublicUrl)}/web/">Back to Jellyfin</a>
            """);

    /// <summary>
    /// Makes the page for an app's own view: a link to the phone's browser, the number that the browser will show, a way
    /// back to Jellyfin and a script that waits for the answer. The direct way is only for the script: in a WebView without
    /// passkeys, Pocket ID leads nowhere and Back does not return from it. In a view on an Apple device, the script shows the
    /// page only to Jellyfin's app, which opens the link on top of itself.
    /// </summary>
    /// <param name="response">The response, for its headers.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="id">The ID of the request, for the link.</param>
    /// <param name="number">The number of the request.</param>
    /// <param name="returnUrl">Where to go afterwards, below the public URL.</param>
    /// <param name="apple">Whether the app is on an Apple device.</param>
    /// <returns>The page.</returns>
    public static ContentResult WaitForBrowser(
        HttpResponse response, PocketIdSettings settings, string id, int number, string returnUrl, bool apple)
    {
        var start = settings.PublicUrl + "/PocketId/start";
        var back = "returnUrl=" + Uri.EscapeDataString(returnUrl[settings.PublicUrl.Length..]);
        var direct = $"{start}?direct=true&{back}";
        return Page(
            response,
            200,
            settings,
            null,
            "Sign in with your passkey",
            "This app cannot use passkeys, but your browser can. Sign in there, then come back to this app.",
            $"""
                <div id="app" hidden><a target="_blank" rel="noopener" href="{Encode(start)}?handover={Encode(id)}">Continue in your browser</a>
                <p>Your browser will ask about this number:</p><p class="number">{number}</p><p role="status">Waiting for you to sign in...</p>
                </div><a id="next" hidden href="{Encode(start)}?{Encode(back)}">Try again</a><a class="quiet" href="{Encode(settings.PublicUrl)}/web/">Back to Jellyfin</a>
                """,
            direct,
            apple);
    }

    /// <summary>
    /// Makes the page that asks whether the app may sign in. On the network of the app it shows the app's number. From
    /// elsewhere the person has to choose it out of several.
    /// </summary>
    /// <param name="response">The response, for its headers.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="ticket">The ticket.</param>
    /// <param name="name">The Pocket ID username.</param>
    /// <param name="numbers">The app's number alone, or with others to choose from.</param>
    /// <returns>The page.</returns>
    public static ContentResult ConfirmHandOver(
        HttpResponse response, PocketIdSettings settings, string ticket, string name, IReadOnlyCollection<int> numbers)
    {
        const string Warning = "Go on only if you have just pressed “Sign in with Pocket ID” in the Jellyfin app on your own device";
        const string Danger = "Whoever sent you a link to this page would get into your account.";
        var choice = numbers.Count == 1
            ? $"""
                <p class="number">{numbers.First()}</p><p>{Encode(Warning)} and see the same number there. {Encode(Danger)}</p>
                <button type="button">Sign in the app</button>
                """
            : $"<p>{Encode(Warning)}. {Encode(Danger)}</p><p>Choose the number that the app shows:</p>"
                + string.Concat(numbers.Select(n => $"""<button type="button" data-number="{n}">{n}</button>"""));
        return Page(
            response,
            200,
            settings,
            ticket,
            "Sign in the app?",
            $"You are signing in as “{name}”.",
            $"""<form class="approve" method="post">{choice}<button type="button" class="plain" data-cancel>Cancel</button></form>""");
    }

    /// <summary>Makes a page that explains a refusal.</summary>
    /// <param name="response">The response, for its headers.</param>
    /// <param name="refusal">The refusal.</param>
    /// <param name="settings">The settings, if there are any.</param>
    /// <param name="actions">Whether to offer signing in again in this browser.</param>
    /// <returns>The page.</returns>
    public static ContentResult Refused(
        HttpResponse response, Refusal refusal, PocketIdSettings? settings, bool actions = true) => Page(
        response,
        refusal.Status,
        settings,
        null,
        refusal.Title,
        refusal.Message,
        settings is null || !actions ? string.Empty : $"""
            <a href="{Encode(settings.PublicUrl)}/PocketId/start">Try again</a><a class="plain" href="{Encode(settings.PublicUrl)}/web/">Back to Jellyfin</a>
            """);

    private static ContentResult Page(
        HttpResponse response,
        int status,
        PocketIdSettings? settings,
        string? ticket,
        string title,
        string text,
        string actions,
        string? direct = null,
        bool apple = false)
    {
        var nonce = Secrets.New();
        var waits = direct is null ? string.Empty : $" data-direct=\"{Encode(direct)}\"" + (apple ? " data-apple" : string.Empty);
        var script = ticket is null && direct is null ? string.Empty : $"""
            <noscript><p>This page needs JavaScript.</p></noscript><script nonce="{nonce}">{Script}</script>
            """;
        response.Headers.ContentSecurityPolicy =
            $"default-src 'none'; script-src 'nonce-{nonce}'; style-src 'nonce-{nonce}'; connect-src 'self'; "
            + "base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        return new ContentResult
        {
            StatusCode = status,
            ContentType = "text/html; charset=utf-8",
            Content = $"""
                <!doctype html>
                <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>{Encode(title)}</title><style nonce="{nonce}">{Style}</style></head>
                <body><main data-base="{Encode(settings?.PublicUrl)}" data-ticket="{Encode(ticket)}"{waits}><h1>{Encode(title)}</h1><p>{Encode(text)}</p>{actions}</main>{script}</body></html>
                """,
        };
    }

    private static string Encode(string? text) => HtmlEncoder.Default.Encode(text ?? string.Empty);
}
