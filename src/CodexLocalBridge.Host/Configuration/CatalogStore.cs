namespace CodexLocalBridge.Host.Configuration;

internal sealed class CatalogStore(BridgeCatalog initial)
{
    private BridgeCatalog _current = initial;

    public BridgeCatalog Current => Volatile.Read(ref _current);
    public void Publish(BridgeCatalog catalog) => Volatile.Write(ref _current, catalog);
}
