// In-memory adapter for testing production settings logic outside an AppContainer.
namespace Windows.Storage
{
    public enum ApplicationDataCreateDisposition { Always }
    public sealed class ApplicationData
    {
        public static ApplicationData Current { get; } = new();
        public ApplicationDataContainer LocalSettings { get; } = new();
        public StorageFolder LocalFolder { get; } = new();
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
            set => base[key] = value;
        }
    }
    public sealed class ApplicationDataContainer
    {
        public SettingsValues Values { get; } = new();
        private readonly Dictionary<string, ApplicationDataContainer> _containers = new();
        public ApplicationDataContainer CreateContainer(string name, ApplicationDataCreateDisposition disposition)
        {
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
        public void Warn(string category, string message) => throw new Exception($"{category}: {message}");
    }
}
