namespace NetworkCentral.Core
{
    /// <summary>Names shown to people. Kept in one place so the product can be renamed in one edit.</summary>
    public static class ProductInfo
    {
        /// <summary>The product as a whole, used by the installer and in the About box.</summary>
        public const string ProductName = "Network Central for XProtect";

        /// <summary>The plugin's name in the Management Client and the Smart Client.</summary>
        public const string PluginName = "Network Central";

        /// <summary>The Smart Client tab.</summary>
        public const string TabName = "Network";

        /// <summary>Shown as the plugin's manufacturer.</summary>
        public const string Manufacturer = "Solutions Central";

        /// <summary>Folder under ProgramData (Event Server) and LocalAppData (each Smart Client user) for the plugin's files.</summary>
        public const string DataFolderName = "NetworkCentral";

        /// <summary>The folder name before the product was Network Central. Its files are copied over once.</summary>
        public const string LegacyFolderName = "XpUnifi";
    }
}
