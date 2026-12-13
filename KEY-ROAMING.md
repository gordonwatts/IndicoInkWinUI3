# Using IndicoInk on multiple Windows PCs

Enter your Indico and agenda-extraction keys in Settings on each PC. Where the provider allows it, issue a separate key per device with only the access you need. This lets you revoke a lost PC's key at the provider while continuing to work elsewhere. If you must reuse a key, transfer it through a trusted password manager approved for that account. If a PC goes missing, revoke any shared key at the provider and update every remaining copy. Clearing a saved key locally does not revoke it.

## Can Windows do this automatically?

Windows has mechanisms for roaming credentials. Neither gives IndicoInk a reliable way to share API keys across the personal and managed PCs it supports.

- [Credentials.cs](src/IndicoInk.Core/Credentials.cs) writes generic credentials using local-machine persistence (2) for the signed-in user. Switching to [enterprise persistence](https://learn.microsoft.com/en-us/windows/win32/api/wincred/ns-wincred-credentialw) (3) can still leave a credential local when the account lacks a roaming profile. A shared OneDrive folder alone does not supply that profile.
- [Credential Locker](https://learn.microsoft.com/en-us/windows/apps/develop/security/credential-locker) supports Microsoft account roaming in WinUI. Microsoft documents a limit of 20 credentials per app, recommends it for passwords, and says new credentials saved under a domain sign-in do not roam. Do not assume the same behavior for every managed identity. The [PasswordVault API](https://learn.microsoft.com/en-us/uwp/api/windows.security.credentials.passwordvault) also allows ordinary desktop processes outside AppContainer to access the user's other lockers. Treat the Windows user session as a trust boundary.

## Recommendation

Keep local storage as the default. Keep keys out of the library, sync records, diagnostic logs and exports. Encrypting a file in the notes folder would still require secure delivery, recovery and rotation of a separate decryption key. Storing that key beside the file would give a folder recipient both pieces.

Before offering an opt-in integration, use dummy credentials on two PCs to verify add, update, offline conflict, removal and account change. Repeat with personal and organization-managed sign-ins and both installed and unpackaged builds. Verify that a disabled or unavailable provider leaves the existing local key intact and that users can tell which device has which credential. This assessment is based on documentation and source inspection. Cross-device behavior has not been tested.
