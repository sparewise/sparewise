# MSI and machine-wide install: assessment

Question from procurement and IT: can Sparewise be deployed as an MSI, machine-wide, through
Intune or SCCM? Short answer: **use the Microsoft Store package for managed fleets today; the
Velopack installer stays per user; a Velopack "machine-wide bootstrap" MSI exists but is not
recommended; a true machine-wide MSI is not built.** Details and the reasoning follow.

## What exists

| Form | Scope | Rights | Updates | Managed deployment |
|---|---|---|---|---|
| Microsoft Store package (MSIX, ID 9NHXHFH3CF1B) | Per user, provisionable per device | None | Store (or Store policy) | **Intune: Microsoft Store app (new)**, assign required/available; SCCM via Store for Business successor flows; provisioning packages |
| Velopack installer `Sparewise-win-Setup.exe` | Per user, `%LocalAppData%\Sparewise` | None | Built in (GitHub releases), governed by the `AutomaticUpdates` policy | Intune Win32 app in **user context** with `--silent`; detection on `%LocalAppData%\Sparewise\current\Sparewise.App.exe` |
| Portable zip, npm package (`sparewise`), winget | Per user | None | Manual / npm / winget | Scripts |

## Does Velopack support an MSI or machine-wide install?

Velopack 1.2 (`vpk pack --msi`) can produce a **machine-wide bootstrap MSI**: an MSI installed
by an administrator that places the Setup.exe on the machine and runs it for each user at
sign-in, so every user gets their own per-user copy. This is the Squirrel "deployment tool"
model. It is **not** a machine-wide program install: the program still lives in each user's
profile, updates per user, and the MSI itself carries no files to patch.

Consequences:

- Install footprint is N copies for N users; roaming or shared PCs get one per profile.
- Uninstalling the MSI does not remove the per-user copies.
- Detection rules in Intune must still look in the user profile.
- The MSI is produced per release, but SCCM/Intune would reinstall it only to change the
  bootstrapped Setup.exe version; per-user updates continue through Velopack or stop under
  `AutomaticUpdates = 0`.

Velopack has no `ProgramFiles` / all-users mode (an open feature request in the Velopack
repository at the time of writing). A real machine-wide install would need a different packaging
route (WiX MSI of the self-contained publish output, or MSIX with provisioning), and the app's
own assumptions would need review: set-aside items and data live under `%LocalAppData%`, which
is per user by design, so a shared install still has per-user data; the "start at sign-in" Run
key is per user; updates for an all-users install must run elevated, which the app never does.

## What Intune and SCCM need, by route

### Microsoft Store app (recommended)

- Intune: Apps > Windows > Add > Microsoft Store app (new) > search Sparewise (or paste ID
  `9NHXHFH3CF1B`) > assign. Install context user or system (system provisions for all users).
  Updates arrive through the Store; the Store's own policies control them.
- Policy: the ADMX in `packaging/enterprise` applies to the Store copy too, except
  `AutomaticUpdates` (the Store updates it).
- Offline (no Store access): the organization downloads the offline MSIX package through
  Intune's Store app flow or WinGet and provisions it (`DISM /Add-ProvisionedAppxPackage` or
  Intune LOB app). The package is signed by the Store.

### Velopack installer as a Win32 app

- Wrap `Sparewise-win-Setup.exe` with the IntuneWinAppUtil; install command
  `Sparewise-win-Setup.exe --silent`; uninstall `%LocalAppData%\Sparewise\Update.exe --uninstall`.
- Install behavior: **User**. Detection: file `%LocalAppData%\Sparewise\current\Sparewise.App.exe`.
- Set `AutomaticUpdates` by policy: `0` if IT deploys versions itself, `1` or `2` to let the
  installed copy update from GitHub (allow the GitHub hosts through the proxy).
- SCCM: same command, deploy to user collections.

### Machine-wide bootstrap MSI (`vpk pack --msi`)

Possible to add to `packaging/build-installer.ps1` with one flag; **not recommended** because
the result is still per-user copies with the drawbacks above, and the Store route gives
provisioning without them. Not implemented in this change.

## Recommendation

1. Managed fleets: **Microsoft Store app through Intune**, policy through the ADMX/Intune
   settings in `deploy.md`, audit through the event log.
2. Where the Store is blocked: the Velopack installer as a user-context Win32 app, with
   `AutomaticUpdates = 0` and IT redeploying versions, or `2` with the GitHub hosts allowed.
3. Do not ship the Velopack bootstrap MSI: it would promise machine-wide and deliver per user.
4. Revisit a true machine-wide install only if customers need shared PCs with one copy; it is
   a separate packaging project (WiX or MSIX provisioning with a Program Files install) and
   touches the app's per-user assumptions, so it is not small or safe to add as a side change.

## Code signing

The Store package is signed by the Store. The Velopack installer, the portable zip and the npm
package carry whatever signature the release pipeline applies; an Authenticode certificate
(EV or OV) on `Sparewise-win-Setup.exe`, `Sparewise.App.exe` and `sparewise.exe` removes
SmartScreen warnings and lets Intune/AppLocker publisher rules work. This needs a signing
certificate.
