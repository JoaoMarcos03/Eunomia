# Security policy

Eunomia is used on production databases, so security reports are taken seriously and handled before any other work.

## Supported versions

Only the latest beta release gets security fixes. Fixes are not backported to older betas: update to the latest release (Help › Check for updates, or the [releases page](https://github.com/JoaoMarcos03/Eunomia/releases)).

| Version | Supported |
| --- | --- |
| Latest `1.0.0-beta.*` release | Yes |
| Older betas and `0.x` builds | No |

## Reporting a vulnerability

**Do not open a public issue, discussion or pull request for a security problem.**

Report it privately through GitHub's private vulnerability reporting: open the repository's **Security** tab and choose **Report a vulnerability** (or go straight to [the new advisory form](https://github.com/JoaoMarcos03/Eunomia/security/advisories/new)). Only the maintainer sees the report, and the fix can be discussed and prepared in the same private advisory.

Please include:

- the Eunomia version (Help › About) and the operating system;
- the server type and version (MySQL or MariaDB), and whether SSH or TLS is involved;
- the steps to reproduce it, and what an attacker gains (data read or changed, code run, secrets exposed);
- a proof of concept, if you have one. Use test data only: never send real credentials, connection strings or data from a production database.

## What to expect

- An acknowledgement within 7 days.
- A first assessment (confirmed or not, and how severe) within 14 days.
- For a confirmed problem: a fix in a new beta release as soon as it is ready, with the target depending on the severity. You are kept informed in the advisory while it is being fixed.
- Coordinated disclosure: the advisory is published once the fixed release is available. You are credited in the advisory and in `CHANGELOG.md`, unless you prefer not to be.

Eunomia is maintained by one person in their own time, so these are targets, not guarantees.

## Scope

In scope: the Eunomia application and its release packages (connection handling, SSH and TLS, the secret vault, imports and exports, the SQL log, crash reports, the update check). Problems in a dependency (Avalonia, MySqlConnector, SSH.NET, SQLite) are welcome too, but should also be reported to that project.

Out of scope: vulnerabilities in the MySQL or MariaDB server itself, and attacks that need someone who already controls the user's account or machine.

## Background

- [Threat model](docs/threat-model.md): what Eunomia protects, from whom, and how.
- [Security audit](docs/security-audit.md): the latest review of the code and its findings.
