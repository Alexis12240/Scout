# Security Policy

## Reporting a Vulnerability

Please **do not** report security vulnerabilities through public GitHub issues,
pull requests, or discussions.

Instead, report them privately via GitHub's **Private Vulnerability Reporting**
("Report a vulnerability" in the repository's **Security** tab) or directly to
the maintainer if private reporting is unavailable.

Please include:
- A clear description of the issue and the affected component (for example:
  `Scout.App`, `Scout.Core`, `Scout.Ntfs.Service`, `Scout.KeyBridge`,
  `Scout.Setup`, or update feed verification).
- Steps to reproduce or a minimal proof of concept.
- Affected version or commit hash.
- Any relevant logs (redacting personal file paths or local index data).

You should expect an initial acknowledgment within **7 days**, along with status
updates while the issue is investigated and mitigated.

## Scope

In scope for Scout source code and official releases (`Alexis12240/Scout-releases`):
- Privilege boundaries and IPC between `Scout.App` (standard user),
  `Scout.KeyBridge` (protected shortcut helper), and `Scout.Ntfs.Service`
  (optional elevated SYSTEM service).
- Local installer/updater integrity (`Scout.Setup`, SHA-256 manifest checks,
  and RSA-PSS signed update feed verification).
- Parsing and sandboxing issues when indexing untrusted local documents or
  rendering previews (PDF, Office XML, HTML/WebView2, media metadata).

Out of scope:
- Vulnerabilities exclusively inside third-party external tools or model weights
  downloaded separately (`ffmpeg`, `poppler`, `llama.cpp`, `whisper.cpp`),
  which should also be reported upstream unless caused by how Scout invokes or
  verifies them.
- Windows SmartScreen / unsigned binary warnings on preview builds that
  explicitly ship without an Authenticode certificate.

## Disclosure

Once a fix is verified and published (or a mitigation is documented), credit
will be given to the reporter upon request.
