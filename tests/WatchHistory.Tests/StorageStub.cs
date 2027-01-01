// In-memory adapter for testing production settings logic outside an AppContainer.
namespace Windows.Storage
{
    public enum ApplicationDataCreateDisposition { Always }
    public sealed class ApplicationData
    {
        public static ApplicationData Current { get; } = new();
        public ApplicationDataContainer LocalSettings { get; } = new();
        public StorageFolder LocalFolder { get; } = new();
        public StorageFolder LocalCacheFolder { get; } = new();
    }
    public sealed class StorageFolder
    {
        public string Path { get; } = System.IO.Directory.CreateTempSubdirectory("watch-history-tests-").FullName;
    }
    public sealed class SettingsValues : Dictionary<string, object>
    {
        public new object this[string key]
        {
            get => TryGetValue(key, out var value) ? value : null!;
            set
            {
                // Simulate the documented per-value Windows settings quota.
                if (value is string text && System.Text.Encoding.Unicode.GetByteCount(text) > 8192)
                    throw new InvalidOperationException("The size of the state manager setting value has exceeded the limit.");
                base[key] = value;
            }
        }
    }
    public sealed class ApplicationDataContainer
    {
        public static bool FailReads { get; set; }
        public SettingsValues Values { get; } = new();
        private readonly Dictionary<string, ApplicationDataContainer> _containers = new();
        public ApplicationDataContainer CreateContainer(string name, ApplicationDataCreateDisposition disposition)
        {
            if (FailReads) throw new System.IO.IOException("Simulated settings container read failure");
            if (!_containers.TryGetValue(name, out var container))
                _containers[name] = container = new();
            return container;
        }
    }
}
namespace StremioXboxPrototype.Services
{
    public sealed class DiagnosticsService
    {
        public static DiagnosticsService Current { get; } = new();
        // Unexpected warnings fail the run; tests that exercise a recovery path opt in.
        public static int ExpectedWarnings { get; set; }
        public static string? LastWarning { get; private set; }
        public void Warn(string category, string message)
        {
            LastWarning = $"{category}: {message}";
            if (ExpectedWarnings <= 0) throw new Exception(LastWarning);
            ExpectedWarnings--;
        }
    }
}
