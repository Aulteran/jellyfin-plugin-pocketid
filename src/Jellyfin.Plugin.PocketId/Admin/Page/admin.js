// The admin page. Everything that comes from outside (names, groups, errors) goes in as text, never as HTML.
// Jellyfin gives this file to anybody, so it holds no data.

const warningTexts = {
    administratorWithoutAccess: (w, name) => `${name} has lost access in Pocket ID but is a Jellyfin administrator, so the account was not disabled. If passwords are allowed, it can still sign in with one. Take away the administrator rights or disable the account in Jellyfin if this is right.`,
    recoveryAdministratorUnusable: (w, name) => `The recovery administrator ${name} cannot sign in with a password any more. Repair the account or choose another one now. Otherwise nobody can sign in if Pocket ID stops working.`,
    recoveryAdministratorLockout: (w, name) => `Jellyfin disables the recovery administrator ${name} after ${w.detail} wrong passwords. Anybody who can open the login page and knows or guesses the name can do that, and then nobody may be able to sign in if Pocket ID stops working. Better: a long random password, and under Dashboard, Users, set the failed login tries of this account to -1.`,
    recoveryAdministratorNoRemoteAccess: (w, name) => `The recovery administrator ${name} may not connect from outside your home network. If you are away when Pocket ID stops working, you cannot sign in. If you want to be able to, allow remote connections for this account under Dashboard, Users.`,
    recoveryAdministratorSchedule: (w, name) => `The recovery administrator ${name} has an access schedule and can sign in only at some hours. At all others nobody may be able to sign in if Pocket ID stops working. If this is not on purpose, delete the schedule under Dashboard, Users.`,
    recoveryAdministratorClosedNow: (w, name) => `The recovery administrator ${name} cannot sign in at this hour, because of the access schedule of the account. If Pocket ID stopped working now, nobody might be able to sign in. Delete the schedule under Dashboard, Users.`,
    passwordSettingPending: (w, name) => `The passwords setting has not reached ${name} yet. The plugin tries again. If this stays, look at Jellyfin's log.`,
    signOutPending: (w, name) => `The link of ${name} was removed, but not all sessions of the account could be ended. The plugin tries again at the next sync and when Jellyfin restarts. To shut the person out now, disable the account under Dashboard, Users.`,
    passwordRefusedOutsideSetting: (w, name) => `${name} cannot use a password, although the setting allows it. Save the passwords setting again to correct this.`,
    setupAccountLeftOver: (w, name) => `The account ${name} was left behind when creating an account was interrupted. It is disabled and not needed. You can delete it under Dashboard, Users.`,
    jellyfinNotTested: w => `This is Jellyfin ${w.detail}, which is newer than the last version the plugin was tested with. Check that signing in still works, and look for a newer version of the plugin.`,
    linkedToOtherIssuer: w => `Accounts linked to another Pocket ID address: ${w.detail}. These people cannot sign in with Pocket ID. Remove each link and link the account again.`,
    scimGroupNotChosen: () => 'The group ID is empty, so syncing gives nobody access. Choose the group under "Sync from Pocket ID".',
    scimGroupNotSent: () => 'Pocket ID has not sent the group that is chosen for syncing. Check that the group ID is right and that the client in Pocket ID is restricted to this group.',
    scimGroupLooksDifferent: w => `The group name in the settings and the group chosen for syncing ("${w.detail}") look like different groups. Check that both are the same one. If they are, you can ignore this.`,
    loginButtonOldAddress: () => 'The button on the login page leads to another address than the public address in the settings. Correct it under "Button on the login page".'
};

const scimProblems = {
    Failed: 'The plugin could not do what Pocket ID asked. Jellyfin\'s log has details.',
    BadRequest: 'Pocket ID sent something that the plugin does not understand.',
    SomeoneWaits: 'Somebody in the group could not get an account and waits for you. See "People waiting for you".',
    GroupsNotSent: 'Pocket ID sent people but no groups, so the plugin cannot see who has access. Restrict the client in Pocket ID to the Jellyfin group.',
    TooMany: 'Pocket ID has more people, groups or members than the plugin keeps, so it refused new ones. Everybody who was there before still works. Restrict the client in Pocket ID to the Jellyfin group.',
    GroupRemoved: 'The chosen group was deleted in Pocket ID, or the client there does not allow it any more.'
};

const storeProblems = {
    Damaged: 'The plugin\'s stored data is damaged or missing. Signing in with Pocket ID and syncing are off, and nothing is changed. Restore the "pocketid" folder in Jellyfin\'s data folder from a backup and restart Jellyfin. The recovery guide explains how.',
    NewerVersion: 'The plugin\'s stored data was written by a newer version of the plugin. Signing in with Pocket ID and syncing are off, and nothing is changed. Install the newer version again and restart Jellyfin.',
    Unreadable: 'The plugin\'s stored data cannot be read. Signing in with Pocket ID and syncing are off, and nothing is changed. Check that Jellyfin may read the "pocketid" folder in its data folder, and restart Jellyfin.',
    ChangedOutside: 'The plugin\'s stored data was changed, replaced or taken away while Jellyfin was running. Signing in with Pocket ID and syncing are off, and nothing is overwritten. Check the "pocketid" folder in Jellyfin\'s data folder, for example that its disk is there, and restart Jellyfin.'
};

const connectionResults = {
    Ok: 'Works. The client ID and secret are not part of this test: they are checked at the first sign-in.',
    Unreachable: 'No answer. Check the address, and that this server can reach Pocket ID with a valid certificate.',
    NotSignInService: 'Something answered, but not Pocket ID. Check the address.',
    OtherAddress: 'Pocket ID answered, but it says that its address is another one. Use exactly the address that Pocket ID is configured with (APP_URL).',
    Busy: 'Another test is running. Try again in a moment.'
};

const accessTexts = {
    Granted: 'has access',
    Removed: 'removed from the group',
    Disabled: 'disabled in Pocket ID',
    Unknown: 'access not known yet'
};

class Problem extends Error {
    constructor(message, fields) {
        super(message);
        this.fields = fields;
    }
}

async function call(method, path, body, wantsStatus) {
    const headers = { Authorization: `MediaBrowser Token="${ApiClient.accessToken()}"` };
    if (body !== undefined) {
        headers['Content-Type'] = 'application/json';
    }

    let response;
    try {
        response = await fetch(ApiClient.getUrl(`PocketId/admin/${path}`), {
            method, headers, body: body === undefined ? undefined : JSON.stringify(body), cache: 'no-store'
        });
    } catch {
        throw new Problem('Jellyfin did not answer.');
    }

    const text = await response.text();
    let answer = null;
    try {
        answer = text ? JSON.parse(text) : null;
    } catch {
        // Not from the plugin.
    }

    if (!response.ok) {
        throw new Problem(
            answer?.message ?? (answer?.errors ? 'Some settings are not right. See below.' : `Jellyfin refused this (${response.status}).`),
            answer?.errors);
    }

    return wantsStatus ? response.status : answer;
}

function element(tag, text, className) {
    const made = document.createElement(tag);
    if (text !== undefined) {
        made.textContent = text;
    }

    if (className) {
        made.className = className;
    }

    return made;
}

function button(text, onClick, label) {
    const made = element('button', text, 'raised emby-button');
    made.type = 'button';
    if (label) {
        made.setAttribute('aria-label', label);
    }

    made.addEventListener('click', onClick);
    return made;
}

function option(value, text) {
    const made = element('option', text);
    made.value = value;
    return made;
}

const when = date => new Date(date).toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' });

export default function (view) {
    const find = id => view.querySelector(`#${id}`);
    const same = (a, b) => (a ?? '').replaceAll('-', '').toLowerCase() === (b ?? '').replaceAll('-', '').toLowerCase();

    let data = {};
    let shown = 0;
    let closeDialog = () => {};

    function nameOf(id) {
        return data.users.find(u => same(u.id, id))?.name ?? 'a deleted account';
    }

    function say(text, kind) {
        const box = find('pidMessage');
        box.className = `pid-box pid-${kind}`;
        find('pidMessageText').textContent = text;
        // The button that was used may be gone. Somebody with a keyboard must not start again at the top.
        if (!document.activeElement || document.activeElement === document.body) {
            box.focus({ preventScroll: true });
        }
    }

    function hush() {
        find('pidMessage').className = 'pid-box pid-empty';
        find('pidMessageText').textContent = '';
    }

    /** Runs what a button does, once at a time, and says how it went. */
    async function run(trigger, action) {
        if (trigger.disabled) {
            return;
        }

        const visit = shown;
        let focus = () => {};
        hush();
        trigger.disabled = true;
        try {
            const done = await action();
            if (visit === shown && done) {
                say(done, 'good');
            }
        } catch (error) {
            if (visit === shown) {
                showFieldProblems(error.fields);
                focus = () => find('pidSettings').querySelector('[aria-invalid=true]')?.focus();
                say(error instanceof Problem ? error.message : 'Something went wrong on this page. Load it again.', 'bad');
            }

            if (!(error instanceof Problem)) {
                console.error('[Pocket ID] the page failed', error);
            }
        } finally {
            trigger.disabled = false;
            focus();
            // A disabled button loses the focus. After a question that was cancelled, nothing else has it, or still the closed dialog.
            const active = document.activeElement;
            if (visit === shown && (active === document.body || find('pidDialog').contains(active))) {
                trigger.focus();
            }
        }
    }

    function ask(title, parts, yes) {
        const dialog = find('pidDialog');
        find('pidDialogTitle').textContent = title;
        find('pidDialogText').replaceChildren(...parts);
        find('pidDialogYes').textContent = yes;
        return new Promise(resolve => {
            closeDialog = answer => {
                closeDialog = () => {};
                if (dialog.open) {
                    dialog.close();
                }

                resolve(answer);
            };
            dialog.showModal();
            find('pidDialogNo').focus();
        });
    }

    function listOf(names) {
        const list = element('ul');
        list.append(...names.map(n => element('li', n)));
        return list;
    }

    // Showing

    async function load(fillForm) {
        const visit = shown;
        const status = await call('GET', 'status');
        if (visit !== shown) {
            return;
        }

        const isReady = status.store === 'Ready';
        find('pidStore').hidden = isReady;
        find('pidMain').hidden = !isReady;
        if (!isReady) {
            find('pidStore').className = 'pid-box pid-bad';
            find('pidStore').textContent = storeProblems[status.store] ?? 'The plugin\'s stored data cannot be used.';
            return;
        }

        const [settings, users, links, waiting, warnings, passwords, scim, loginButton] = await Promise.all([
            call('GET', 'settings'), call('GET', 'users'), call('GET', 'links'), call('GET', 'waiting'), call('GET', 'warnings'),
            call('GET', 'passwords'), call('GET', 'scim'), status.isSetUp ? call('GET', 'login-button') : null
        ]);
        if (visit !== shown) {
            return;
        }

        data = { settings, users, links, waiting, warnings, passwords, scim, loginButton };
        if (fillForm) {
            showSettings();
        }

        showWarnings();
        showAddresses();
        showLinks();
        showScim();
        showWaiting();
        showLoginButton();
        showPasswords();
    }

    function warningText(w) {
        const text = warningTexts[w.kind]?.(w, w.userId ? nameOf(w.userId) : w.username) ?? `Unknown warning: ${w.kind}`;
        return w.since ? `${text} Since ${when(w.since)}.` : text;
    }

    function showWarnings() {
        const list = find('pidWarnings');
        list.replaceChildren(...data.warnings.map(w => element('li', warningText(w), 'pid-box pid-warning')));
        if (data.waiting.length) {
            list.append(element('li', `Waiting for your decision: ${data.waiting.length}. See "People waiting for you".`, 'pid-box pid-warning'));
        }

        if (!data.settings.recoveryAdminId) {
            list.append(element('li', 'No recovery administrator is chosen. Choose one in the settings.', 'pid-box pid-warning'));
        }

        if (!data.scim.isOn) {
            list.append(element('li', 'Syncing from Pocket ID is off. The setup is not complete without it.', 'pid-box pid-warning'));
        }

        if (!list.children.length) {
            list.append(element('li', 'Nothing.', 'pid-box pid-good'));
        }
    }

    function showSettings() {
        const s = data.settings;
        for (const [id, value] of [
            ['pidPublicUrl', s.publicUrl], ['pidIssuerUrl', s.issuerUrl], ['pidClientId', s.clientId], ['pidClientSecret', ''],
            ['pidGroupName', s.groupName], ['pidScimGroupId', s.scimGroupId]
        ]) {
            find(id).value = value ?? '';
        }

        find('pidClientSecretHelp').textContent = s.hasClientSecret
            ? 'A secret is stored. It is never shown. Leave this empty to keep it.'
            : 'No secret is stored yet. Pocket ID shows it once, when you create the client.';
        const select = find('pidRecoveryAdmin');
        const options = data.users.filter(u => u.canBeRecoveryAdmin || same(u.id, s.recoveryAdminId)).map(u => option(u.id, u.name));
        if (!s.recoveryAdminId) {
            options.unshift(option('', 'Choose one'));
        } else if (!data.users.some(u => same(u.id, s.recoveryAdminId))) {
            options.unshift(option(s.recoveryAdminId, 'A deleted account. Choose another one'));
        }

        select.replaceChildren(...options);
        select.value = data.users.find(u => same(u.id, s.recoveryAdminId))?.id ?? s.recoveryAdminId ?? '';
        showFieldProblems();
    }

    function showFieldProblems(problems) {
        for (const input of find('pidSettings').querySelectorAll('[name]')) {
            const problem = problems?.[input.name];
            find(`pid${input.name[0].toUpperCase()}${input.name.slice(1)}Error`).textContent = problem ?? '';
            input.setAttribute('aria-invalid', problem ? 'true' : 'false');
        }
    }

    function showAddresses() {
        const s = data.settings;
        find('pidNoAddresses').hidden = !!s.callbackUrl;
        find('pidAddresses').hidden = !s.callbackUrl;
        find('pidCallback').value = s.callbackUrl ?? '';
        find('pidLogout').value = s.logoutUrl ?? '';
        find('pidEndpoint').value = data.scim.endpoint ?? '';
    }

    function showLinks() {
        const list = find('pidLinks');
        list.replaceChildren(...data.links.map(l => {
            const name = nameOf(l.userId);
            const item = element('li', undefined, 'pid-box');
            item.append(element('div', `${name} is linked to ${l.username ?? 'somebody who has not signed in yet'}`));
            const notes = [accessTexts[l.access] ?? l.access, `linked ${when(l.linkedAt)}`];
            if (l.createdByPlugin) {
                notes.push('account created by the plugin');
            }

            if (l.disabledByPlugin) {
                notes.push('account disabled by the plugin');
            }

            if (l.issuer !== data.settings.issuerUrl) {
                notes.push('linked to another Pocket ID address, so it does not work');
            }

            item.append(element('div', notes.join(' · '), 'pid-help'), element('div', `Pocket ID user ID: ${l.subject}`, 'pid-help'));
            const unlink = button('Remove the link', () => run(unlink, async () => {
                const isOwn = same(l.userId, ApiClient.getCurrentUserId());
                if (!await ask(isOwn ? 'Remove your own link?' : `Remove the link of ${name}?`, [
                    ...isOwn ? [element('p', 'This is your own account. You are signed out too, here and everywhere else, and have to sign in again.', 'pid-box pid-warning')] : [],
                    element('p', `${name} is signed out everywhere: in browsers, in apps and on TVs. The account stays as it is, with its settings and history.`),
                    element('p', howToGetIn(l)),
                    element('p', 'With Pocket ID this account can be used again only when it is linked again. While the person is in the group in Pocket ID, the next sync or sign-in gives them a new, empty account. If their username is already used here, they wait for your decision instead.'),
                    element('p', 'Leaving the group no longer closes this account. To shut the person out, disable it under Dashboard, Users.')
                ], 'Remove the link')) {
                    return null;
                }

                const isDone = await call('DELETE', `links/${l.userId}`, undefined, true) !== 202;
                if (isOwn) {
                    signedOut(isDone);
                    return null;
                }

                await load();
                if (!isDone) {
                    throw new Problem(`The link of ${name} was removed, but not all sessions of the account could be ended. See the warnings.`);
                }

                return `The link of ${name} was removed, and the account was signed out everywhere.`;
            }), `Remove the link of ${name}`);
            const row = element('div', undefined, 'pid-row');
            row.append(unlink);
            item.append(row);
            return item;
        }));
        if (!data.links.length) {
            list.append(element('li', 'No account is linked yet.'));
        }

        fillUnlinked(find('pidLinkUser'));
    }

    /** What is left to somebody without a link. The setting for passwords does not change with it. */
    function howToGetIn(link) {
        const { mode, selected } = data.passwords;
        if (data.users.find(u => same(u.id, link.userId))?.isDisabled) {
            return 'The account is disabled and stays so. Nobody can sign in to it until you enable it.';
        }

        if (mode === 'RefuseEveryone' || (mode === 'RefuseSelected' && selected.some(id => same(id, link.userId)))) {
            return 'The account\'s password is refused, and stays so. Until it is linked again, nobody can sign in to it.';
        }

        return link.createdByPlugin
            ? 'A password would be allowed, but the plugin created this account with a random one that nobody knows. Unless somebody has set another one, nobody can sign in to it until it is linked again or you reset the password.'
            : 'The person can still sign in with the Jellyfin password of the account, if it has one.';
    }

    /** The token of this browser has just ended, so nothing here works any more. */
    function signedOut(isDone) {
        const box = find('pidStore');
        const again = button('Sign in again', () => location.reload());
        const row = element('div', undefined, 'pid-row');
        row.append(again);
        box.replaceChildren(element('div', isDone
            ? 'Your link was removed and you are signed out everywhere.'
            : 'Your link was removed, but not all of your sessions could be ended. When you are signed in again, see the warnings on this page.'), row);
        box.className = 'pid-box pid-warning';
        box.hidden = false;
        find('pidMain').hidden = true;
        again.focus();
    }

    function fillUnlinked(select) {
        const chosen = select.value;
        select.replaceChildren(option('', 'Choose an account'), ...data.users
            .filter(u => !u.isLinked && !same(u.id, data.settings.recoveryAdminId))
            .map(u => option(u.id, u.isDisabled ? `${u.name} (disabled)` : u.name)));
        select.value = [...select.options].some(o => o.value === chosen) ? chosen : '';
    }

    function showScim() {
        const s = data.scim;
        const lines = [s.isOn ? `On. The token was created ${when(s.tokenCreatedAt)}.` : 'Off. Create a token and enter it in Pocket ID.'];
        if (s.isOn) {
            lines.push(s.lastContactAt ? `Last contact from Pocket ID: ${when(s.lastContactAt)}.` : 'Pocket ID has not made contact yet.');
        }

        const parts = lines.map(l => element('p', l));
        if (s.lastFailure) {
            parts.push(element('p', `Last problem, ${when(s.lastFailureAt)}: ${scimProblems[s.lastFailure] ?? s.lastFailure}`, 'pid-box pid-warning'));
        }

        if (s.lastRefusedAt) {
            parts.push(element('p', `Somebody last came with a wrong or old token ${when(s.lastRefusedAt)}. If that was Pocket ID, enter the token there again.`, 'pid-box pid-warning'));
        }

        if (s.isOn && !data.settings.scimGroupId) {
            parts.push(element('p', 'No group is chosen, so syncing gives nobody access. After the first sync, choose the group below.', 'pid-box pid-bad'));
        }

        find('pidScimState').replaceChildren(...parts);
        find('pidScimCreate').textContent = s.isOn ? 'Create a new token' : 'Create the token';
        find('pidScimCreate').hidden = !data.settings.publicUrl;
        find('pidScimRevoke').hidden = !s.isOn;
        const list = find('pidGroups');
        list.replaceChildren(...s.groups.map(g => {
            const item = element('li', undefined, 'pid-box');
            item.append(element('div', g.displayName), element('div', `Group ID: ${g.id}`, 'pid-help'));
            if (g.isConfigured) {
                item.classList.add('pid-good');
                item.append(element('div', 'This is the chosen group.'));
            } else {
                const row = element('div', undefined, 'pid-row');
                const use = button('Use this group', () => run(use, () => useGroup(g)), `Use the group ${g.displayName}`);
                row.append(use);
                item.append(row);
            }

            return item;
        }));
        if (!s.groups.length) {
            list.append(element('li', 'None yet. They appear here after the first sync.'));
        }
    }

    async function useGroup(group) {
        if (!await ask(`Use the group ${group.displayName}?`, [
            element('p', `People in this group get access at the next sync. It has to be the same group as the name in the settings, "${data.settings.groupName}".`)
        ], 'Use this group')) {
            return null;
        }

        // The stored settings, so that nothing half typed is saved with it.
        const s = data.settings;
        await call('PUT', 'settings', {
            publicUrl: s.publicUrl, issuerUrl: s.issuerUrl, clientId: s.clientId, groupName: s.groupName, scimGroupId: group.id
        });
        find('pidScimGroupId').value = group.id;
        await load();
        return 'The group was saved. Now choose "Sync now" in Pocket ID.';
    }

    function showWaiting() {
        const list = find('pidWaiting');
        list.replaceChildren(...data.waiting.map(w => {
            const name = w.username ?? w.subject;
            const item = element('li', undefined, 'pid-box pid-warning');
            item.append(
                element('div', name),
                element('div', w.reason === 'UsernameTaken'
                    ? 'A Jellyfin account that is not linked has the same username. If it belongs to this person, link it. If not, create an account with another name.'
                    : 'Jellyfin does not allow this username. Create an account with another name, or link one.'),
                element('div', `Waiting since ${when(w.since)}. Pocket ID user ID: ${w.subject}`, 'pid-help'));

            const link = element('div', undefined, 'pid-row');
            const select = element('select');
            select.setAttribute('aria-label', `Jellyfin account for ${name}`);
            fillUnlinked(select);
            const linkButton = button('Link this account', () => run(linkButton, async () => {
                if (!select.value) {
                    throw new Problem('Choose the Jellyfin account first.');
                }

                return linkAccount(select.value, w.subject, name);
            }), `Link the chosen account to ${name}`);
            link.append(select, linkButton);

            const create = element('div', undefined, 'pid-row');
            const input = element('input');
            input.type = 'text';
            input.autocomplete = 'off';
            input.placeholder = 'Another username';
            input.setAttribute('aria-label', `New Jellyfin username for ${name}`);
            const createButton = button('Create an account', () => run(createButton, async () => {
                const username = input.value.trim();
                if (!username) {
                    throw new Problem('Type the new Jellyfin username first.');
                }

                await call('POST', 'waiting/create', { subject: w.subject, username });
                await load();
                return `The account ${username} was created for ${name}.`;
            }), `Create an account with this username for ${name}`);
            create.append(input, createButton);

            const forget = button('Remove from this list', () => run(forget, async () => {
                await call('POST', 'waiting/dismiss', { subject: w.subject });
                await load();
                return `${name} was removed from the list. They appear again if they try to sign in or at the next sync.`;
            }), `Remove ${name} from this list`);
            const last = element('div', undefined, 'pid-row');
            last.append(forget);
            item.append(link, create, last);
            return item;
        }));
        if (!data.waiting.length) {
            list.append(element('li', 'Nobody.'));
        }
    }

    async function linkAccount(userId, subject, person) {
        const user = data.users.find(u => u.id === userId);
        if (!await ask(`Link ${user.name}?`, [
            element('p', `${person} will be able to sign in to the Jellyfin account ${user.name} with everything in it. Make sure that it belongs to them.`),
            ...user.isAdministrator ? [element('p', 'This account is a Jellyfin administrator.')] : []
        ], 'Link')) {
            return null;
        }

        await call('PUT', `links/${userId}`, { subject });
        await load();
        return `${user.name} is linked.`;
    }

    function showLoginButton() {
        const state = data.loginButton?.state;
        const text = {
            None: 'The login page has no button for Pocket ID. The plugin can add one to the login disclaimer under Dashboard, Branding. Text that is already there stays.',
            Current: 'The button is on the login page.',
            OldAddress: 'The button is on the login page, but it leads to another address than the public address in the settings.',
            Edited: 'Somebody changed the button in the login disclaimer by hand, so the plugin leaves it alone. To let the plugin manage it again, remove it under Dashboard, Branding.'
        }[state] ?? 'Save the settings first.';
        find('pidButtonState').replaceChildren(element('p', text, state === 'OldAddress' || state === 'Edited' ? 'pid-box pid-warning' : undefined));
        find('pidButtonAdd').hidden = state !== 'None' && state !== 'OldAddress';
        find('pidButtonAdd').textContent = state === 'OldAddress' ? 'Correct the address' : 'Add the button';
        find('pidButtonRemove').hidden = state !== 'Current' && state !== 'OldAddress';
        find('pidButtonByHand').hidden = !state;
        find('pidButtonHtml').textContent = data.loginButton?.html ?? '';
    }

    function showPasswords() {
        const p = data.passwords;
        for (const radio of find('pidPasswords').querySelectorAll('[name=mode]')) {
            radio.checked = radio.value === p.mode;
        }

        const people = data.users.filter(u => !same(u.id, data.settings.recoveryAdminId));
        const gone = p.selected.filter(id => !data.users.some(u => same(u.id, id)));
        find('pidSelectedList').replaceChildren(...[...people, ...gone.map(id => ({ id, name: 'A deleted account' }))].map(u => {
            const label = element('label', undefined, 'pid-check');
            const box = element('input');
            box.type = 'checkbox';
            box.value = u.id;
            box.checked = p.selected.some(id => same(id, u.id));
            const notes = [u.isAdministrator && 'administrator', !u.isLinked && 'not linked, so cannot sign in at all without a password'].filter(Boolean);
            label.append(box, element('span', notes.length ? `${u.name} (${notes.join('; ')})` : u.name));
            return label;
        }));
        showMode();
    }

    const chosenMode = () => find('pidPasswords').querySelector('[name=mode]:checked')?.value;
    const chosenPeople = () => [...find('pidSelectedList').querySelectorAll('input:checked')].map(i => i.value);

    /** The people who could not sign in at all with what is chosen on the page. */
    function findLosers() {
        const mode = chosenMode();
        const people = chosenPeople();
        return mode === 'Allow' ? [] : data.users
            .filter(u => u.needsPassword && (mode === 'RefuseEveryone' || people.includes(u.id)))
            .map(u => u.isAdministrator ? `${u.name} (administrator)` : u.name);
    }

    function showMode() {
        find('pidSelected').hidden = chosenMode() !== 'RefuseSelected';
        const losers = findLosers();
        const box = find('pidLosers');
        box.hidden = !losers.length;
        box.replaceChildren(...losers.length
            ? [element('p', 'These accounts are not linked. They will not be able to sign in at all, except on devices where they are signed in already:'), listOf(losers)]
            : []);
    }

    // What the forms and buttons do

    find('pidSettings').addEventListener('submit', event => {
        event.preventDefault();
        run(event.submitter ?? find('pidSettings').querySelector('[type=submit]'), async () => {
            const value = id => find(id).value.trim();
            const stored = data.settings;
            const issuerUrl = value('pidIssuerUrl');
            if (stored.issuerUrl && issuerUrl.replace(/\/+$/, '') !== stored.issuerUrl && !await ask('Change Pocket ID\'s address?', [
                element('p', 'To the plugin this is another Pocket ID with other people. Everybody has to be linked again: remove each link on this page and link the account again. Until then they cannot sign in with Pocket ID.'),
                element('p', 'The SCIM token stops working and the groups are forgotten, so syncing has to be set up again.'),
                element('p', `Linked accounts now: ${data.links.length}`)
            ], 'Change the address')) {
                return null;
            }

            const body = {
                publicUrl: value('pidPublicUrl'), issuerUrl, clientId: value('pidClientId'), groupName: value('pidGroupName'),
                scimGroupId: value('pidScimGroupId')
            };
            const secret = find('pidClientSecret').value;
            if (secret) {
                body.clientSecret = secret;
            }

            if (find('pidRecoveryAdmin').value) {
                body.recoveryAdminId = find('pidRecoveryAdmin').value;
            }

            await call('PUT', 'settings', body);
            await load(true);
            return 'The settings were saved.';
        });
    });

    find('pidTest').addEventListener('click', event => run(event.currentTarget, async () => {
        const result = find('pidTestResult');
        result.textContent = 'Testing…';
        try {
            const answer = await call('POST', 'connection-test', { issuerUrl: find('pidIssuerUrl').value.trim() });
            result.textContent = connectionResults[answer.result] ?? answer.result;
        } catch (error) {
            result.textContent = '';
            throw error;
        }
    }));

    find('pidLinkForm').addEventListener('submit', event => {
        event.preventDefault();
        run(event.submitter ?? find('pidLinkForm').querySelector('[type=submit]'), async () => {
            const userId = find('pidLinkUser').value;
            const subject = find('pidLinkSubject').value.trim();
            if (!userId || !subject) {
                throw new Problem('Choose the Jellyfin account and enter the Pocket ID user ID.');
            }

            const done = await linkAccount(userId, subject, `The Pocket ID user with the ID ${subject}`);
            if (done) {
                find('pidLinkSubject').value = '';
            }

            return done;
        });
    });

    find('pidScimCreate').addEventListener('click', event => run(event.currentTarget, async () => {
        if (data.scim.isOn && !await ask('Create a new token?', [
            element('p', 'The old token stops working at once. Enter the new one in Pocket ID.')
        ], 'Create a new token')) {
            return null;
        }

        const visit = shown;
        const { token } = await call('POST', 'scim/token');
        if (visit !== shown) {
            return null;
        }

        await load();
        find('pidToken').value = token;
        find('pidTokenBox').hidden = false;
        find('pidToken').focus();
        find('pidToken').select();
        return null;
    }));

    find('pidScimRevoke').addEventListener('click', event => run(event.currentTarget, async () => {
        if (!await ask('Revoke the token?', [
            element('p', 'Syncing stops. Somebody who is removed from the group can then keep using Jellyfin.')
        ], 'Revoke the token')) {
            return null;
        }

        await call('DELETE', 'scim/token');
        hideToken();
        await load();
        return 'Syncing is off.';
    }));

    find('pidButtonAdd').addEventListener('click', event => run(event.currentTarget, async () => {
        await call('POST', 'login-button');
        await load();
        return 'The button is on the login page.';
    }));

    find('pidButtonRemove').addEventListener('click', event => run(event.currentTarget, async () => {
        await call('DELETE', 'login-button');
        await load();
        return 'The button was removed from the login page.';
    }));

    find('pidPasswords').addEventListener('change', showMode);
    find('pidPasswords').addEventListener('submit', event => {
        event.preventDefault();
        run(event.submitter ?? find('pidPasswords').querySelector('[type=submit]'), async () => {
            const [mode, selected] = [chosenMode(), chosenPeople()];
            // Who is linked, or what keeps the recovery administrator out, may have changed since the page was opened.
            [data.users, data.warnings] = await Promise.all([call('GET', 'users'), call('GET', 'warnings')]);
            const losers = findLosers();
            if (mode !== 'Allow' && !await ask(mode === 'RefuseEveryone' ? 'Refuse everybody\'s password?' : 'Refuse these passwords?', [
                ...losers.length
                    ? [element('p', 'These accounts are not linked and will not be able to sign in at all:'), listOf(losers)]
                    : [element('p', 'Everybody concerned is linked and can sign in with Pocket ID.')],
                element('p', `The recovery administrator ${data.settings.recoveryAdminId ? nameOf(data.settings.recoveryAdminId) : ''} can still use a password. Make sure that you know it.`),
                ...data.warnings.filter(w => w.kind.startsWith('recoveryAdministrator')).map(w => element('p', warningText(w), 'pid-box pid-warning')),
                element('p', 'Nobody is signed out by this.')
            ], 'Refuse passwords')) {
                return null;
            }

            const answer = await call('PUT', 'passwords', { mode, selected });
            await load();
            return answer.pending.length ? 'The setting was saved, but it has not reached every account yet. See the warnings.' : 'The setting was saved.';
        });
    });

    for (const copy of view.querySelectorAll('[data-copy]')) {
        copy.addEventListener('click', async () => {
            const input = find(copy.dataset.copy);
            input.focus();
            input.select();
            try {
                // Browsers offer this only on https and localhost.
                await navigator.clipboard.writeText(input.value);
                copy.textContent = 'Copied';
            } catch {
                copy.textContent = 'Selected';
            }

            setTimeout(() => {
                copy.textContent = 'Copy';
            }, 2000);
        });
    }

    find('pidMessageClose').addEventListener('click', hush);
    find('pidDialogYes').addEventListener('click', () => closeDialog(true));
    find('pidDialogNo').addEventListener('click', () => closeDialog(false));
    find('pidDialog').addEventListener('close', () => closeDialog(false));

    function hideToken() {
        find('pidToken').value = '';
        find('pidTokenBox').hidden = true;
    }

    // Jellyfin keeps the page and shows it again, so secrets must not stay in it.
    view.addEventListener('viewshow', () => {
        shown++;
        hush();
        find('pidTestResult').textContent = '';
        load(true).catch(error => say(error instanceof Problem ? error.message : 'Something went wrong on this page. Load it again.', 'bad'));
    });
    view.addEventListener('viewhide', () => {
        shown++;
        closeDialog(false);
        hideToken();
        find('pidClientSecret').value = '';
    });
}
