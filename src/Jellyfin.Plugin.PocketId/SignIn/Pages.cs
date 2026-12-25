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
          const show = (title, text) => {
            main.querySelector('h1').textContent = title;
            main.querySelector('p').textContent = text;
            if (form) form.remove();
            document.getElementById('next').hidden = false;
          };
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
              const response = await fetch(data.base + '/PocketId/complete', {
                method: 'POST', credentials: 'same-origin', cache: 'no-store',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ ticket: data.ticket, deviceId: device(), deviceName: browser(), password: form ? password.value : undefined })
              });
              const answer = await response.json();
              if (form && ['wrong_password', 'password_needed'].includes(answer.error)) return tryAgain(answer.message);
              if (!response.ok) return show(answer.title, answer.message);
              if (answer.accessToken) store(answer);
              location.replace(answer.returnUrl);
            } catch {
              show('Something went wrong', 'Your browser could not finish this. Please start again.');
            }
          };
          history.replaceState(null, '', data.base + '/PocketId/callback');
          if (form) form.addEventListener('submit', event => {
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

    /// <summary>Makes a page that explains a refusal.</summary>
    /// <param name="response">The response, for its headers.</param>
    /// <param name="refusal">The refusal.</param>
    /// <param name="settings">The settings, if there are any.</param>
    /// <returns>The page.</returns>
    public static ContentResult Refused(HttpResponse response, Refusal refusal, PocketIdSettings? settings) => Page(
        response,
        refusal.Status,
        settings,
        null,
        refusal.Title,
        refusal.Message,
        settings is null ? string.Empty : $"""
            <a href="{Encode(settings.PublicUrl)}/PocketId/start">Try again</a><a class="plain" href="{Encode(settings.PublicUrl)}/web/">Back to Jellyfin</a>
            """);

    private static ContentResult Page(
        HttpResponse response, int status, PocketIdSettings? settings, string? ticket, string title, string text, string actions)
    {
        var nonce = Secrets.New();
        var script = ticket is null ? string.Empty : $"""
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
                <body><main data-base="{Encode(settings?.PublicUrl)}" data-ticket="{Encode(ticket)}"><h1>{Encode(title)}</h1><p>{Encode(text)}</p>{actions}</main>{script}</body></html>
                """,
        };
    }

    private static string Encode(string? text) => HtmlEncoder.Default.Encode(text ?? string.Empty);
}
