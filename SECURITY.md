# Security and support policy

EventPump is available under the [Apache License 2.0](LICENSE.txt). It is supplied as-is; no support commitment, warranty, service-level agreement, or promise of future updates is made. Sections 7 and 8 of the license apply, subject to applicable law and any separate written agreement.

## Deployment boundaries

- GlobalPump has no built-in authentication or authorization. Do not expose its endpoints or discovery registry to the public internet or untrusted networks. Use loopback or a trusted, access-controlled private network and appropriate firewall rules.
- Do not use EventPump as a safety system, interlock, emergency shutdown mechanism, or sole means of critical industrial control. Validate suitability, fail-safe behavior, message loss, retries, and recovery independently before production use.
- Back up journals and configuration and protect them with appropriate filesystem permissions. Event names, payloads, diagnostics, and journals may contain sensitive information; avoid storing credentials or confidential data in them.
- Pin a tested version or commit for deployment; test changes in staging before upgrading. A successful CI build is not certification of an application or installation.

## Reporting security concerns

Please use [GitHub private vulnerability reporting](https://github.com/batpox/EventPump/security/advisories/new) if enabled, or contact the repository owner privately through an existing contact channel. Do not include credentials, client data, or exploit details in a public issue. Provide the affected version, configuration, impact, and a minimal safe reproduction with sensitive information removed.

Reports may be reviewed on a best-effort basis. No response time, patch schedule, or continued maintenance is guaranteed. For non-security bugs, use the repository's issue tracker if available and provide a sanitized reproduction.

