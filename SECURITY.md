# Security

PcTuner runs without administrator rights and makes no network connections, but it does read a lot about
the PC, it can pause programs, and it can move files to the Recycle Bin. A flaw in any of that matters.

## What it is built to defend, and what it is not

[docs/security.md](docs/security.md) says, in detail, what PcTuner must not make worse (other accounts and
sandboxed programs reaching its pipe, a planted server, a hostile dashboard, planted data files and links)
and what is not worth defending (a program that already runs as you, at normal rights, can do all of it
without PcTuner). Please read it before reporting; it may answer the question, or show exactly where the
rule you found broken is written down.

## Reporting a vulnerability

Please do not open a public issue for a security problem.

- Preferred: GitHub's private reporting, under the repository's **Security** tab, **Report a vulnerability**.
  <!-- TODO before going public: switch on "Private vulnerability reporting" in the repository settings. -->
- Or write to Bizati Digital at hello@bizati.net.

Say what you did, what happened and what you expected. A way to reproduce it on demo data (`--demo`) or with
a scratch data folder (`PCTUNER_DATA`) is the most useful thing you can send. Please leave out anything
private: account names, full paths, the contents of your own data folder.

You will get an answer saying whether it was reproduced and what happens next. This is a small project, so
that may take some days.

## Supported versions

Only the newest release and the `main` branch get fixes.
