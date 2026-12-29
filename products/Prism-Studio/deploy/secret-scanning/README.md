# Finding Prism AI Studio's keys in a repository

Prism AI Studio issues two kinds of credential that code and web pages hold (L08, section 1.2):

| Credential | Form | Opens |
|---|---|---|
| API key | `psk_` + 12 lower-case letters or digits + `_` + 43 characters of base64url | The apps of one workspace that its scope allows |
| Embed token | `pet_` + the same | One app, from the origins it lists |

Studio stores neither: it keeps the 12-character prefix and a SHA-256 hash, and shows a value once, when it is made. A value that turns up in a repository, a log or a ticket should be revoked at once (`DELETE /api/v1/workspaces/{workspace}/keys/{id}` or `…/embed-tokens/{id}`) and replaced.

## The pattern

```
\b(psk|pet)_[a-z0-9]{12}_[A-Za-z0-9_-]{43}\b
```

The prefix of a found value (the 12 characters after `psk_` or `pet_`) names the credential in the workspace's list of keys or tokens, without the value.

## Scanners

- **gitleaks**: [`gitleaks.toml`](gitleaks.toml) holds the two rules; add it to a repository's configuration with `[extend] path = "…/gitleaks.toml"`.
- **GitHub secret scanning**: add a custom pattern for each kind, with the pattern above restricted to its prefix (`psk_…` or `pet_…`).
- **Any other scanner**: the pattern above is plain PCRE.
