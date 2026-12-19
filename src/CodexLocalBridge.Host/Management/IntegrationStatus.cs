using CodexLocalBridge.Management.Integration;

namespace CodexLocalBridge.Host.Management;

internal sealed record IntegrationStatus(bool Installed, bool Inconsistent, bool Prepared, bool CodexRunning, bool CliAvailable, bool BackupAvailable, IReadOnlyList<ModelRegistration> Registrations);
