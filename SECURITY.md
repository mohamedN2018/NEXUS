# Security

NEXUS works with administrator rights, so weaknesses in it matter.

## Report a weakness

Please do not open a public issue. Choose **Security → Report a vulnerability** on the GitHub page of this project, and describe the version, the steps and the effect. This is a small project without a guaranteed response time.

Only the latest version gets corrections.

## Check your download

Compare the SHA-256 of the file with the one in the release notes:

```powershell
Get-FileHash .\NEXUS-Setup.exe
```

Download NEXUS only from the releases of this project.

## More

- [Threat model](docs/THREAT_MODEL.md): attackers, protection, findings and what remains
- [Network security](docs/NETWORK_SECURITY.md): what NEXUS changes in Windows and how it is undone
