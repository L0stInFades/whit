namespace Whit;

sealed class BrowserPreferences
{
    readonly Store store;
    internal bool HttpsOnly { get; private set; }
    internal bool Strict { get; private set; }
    internal int SearchEngine { get; private set; }

    internal BrowserPreferences(Store store)
    {
        this.store = store;
        HttpsOnly = store.Setting("https") != 0;
        Strict = store.Setting("strict") != 0;
        long engine = store.Setting("search");
        if (engine >= 0 && engine < AddressPolicy.SearchEngines.Length) SearchEngine = (int)engine;
    }

    internal void SetSearchEngine(int index)
    {
        if (SearchEngine == index) return;
        store.SetSearchEngine(index);
        SearchEngine = index;
    }

    internal void SetPrivacy(bool httpsOnly, bool strict)
    {
        store.SetPrivacy(httpsOnly, strict);
        HttpsOnly = httpsOnly;
        Strict = strict;
    }
}
