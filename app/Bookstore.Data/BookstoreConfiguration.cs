using System;
using System.Collections.Generic;
using Microsoft.Extensions.Configuration;

namespace BobsBookstoreClassic.Data
{
    public sealed class BookstoreConfiguration
    {
        private static readonly Lazy<BookstoreConfiguration> Lazy = new Lazy<BookstoreConfiguration>(() => new BookstoreConfiguration());

        private static BookstoreConfiguration Instance => Lazy.Value;

        private readonly Dictionary<string, string> _appSettings = new Dictionary<string, string>();
        private readonly Dictionary<string, string> _connectionStrings = new Dictionary<string, string>();

        private BookstoreConfiguration() { }

        public static void Initialize(IConfiguration configuration)
        {
            foreach (var kvp in configuration.AsEnumerable())
            {
                if (kvp.Value != null)
                    Instance._appSettings[kvp.Key] = kvp.Value;
            }

            var connStrings = configuration.GetSection("ConnectionStrings");
            foreach (var child in connStrings.GetChildren())
            {
                if (child.Value != null)
                    Instance._connectionStrings[child.Key] = child.Value;
            }

            // Environment variable overrides
            foreach (var key in new List<string>(Instance._appSettings.Keys))
            {
                var envKey = key.Replace("/", "__").Replace(":", "__");
                var envVal = Environment.GetEnvironmentVariable(envKey) ?? Environment.GetEnvironmentVariable(key);
                if (envVal != null)
                    Instance._appSettings[key] = envVal;
            }
        }

        public static void AddSetting(string key, string value)
        {
            Instance._appSettings[key] = value;
        }

        public static string GetSetting(string key)
        {
            return Instance._appSettings.TryGetValue(key, out var val) ? val : string.Empty;
        }

        public static T GetSetting<T>(string key)
        {
            var value = GetSetting(key);
            return (T)Convert.ChangeType(value, typeof(T));
        }

        public static void AddConnectionString(string key, string value)
        {
            Instance._connectionStrings[key] = value;
        }

        public static string GetConnectionString(string key)
        {
            return Instance._connectionStrings.TryGetValue(key, out var val) ? val : string.Empty;
        }
    }
}
