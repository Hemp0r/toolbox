# Security policy

## Reporting a vulnerability

Please do not open a public issue for security problems.

Report them privately: open the **Security** tab of this repository and choose **Report a vulnerability**. This also
applies to the modules in [toolbox-module](https://github.com/Hemp0r/toolbox-module).

Helpful are:

- the image tag you run, for example `sha-…`
- what you did, what happened and what you expected
- what an attacker could gain, and which access they need for it

Leave out real tokens, passwords, host names and personal data.

Toolbox is maintained in spare time, so there is no guaranteed response time.

## Supported versions

Fixes go into the latest image, `ghcr.io/hemp0r/toolbox:latest`, and into the latest version of each module.

## What Toolbox protects, and what it does not

The [module contract](docs/modul-vertrag.md#schutz) describes how modules are isolated and which gaps remain (in
German).
