using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Pickles_Playlist_Editor.Utils
{
    /// <summary>
    /// The AcoustID application key, baked in at build time (from ACOUSTID_KEY) as assembly metadata. Never in the repo,
    /// never logged. Null in a build made without it.
    /// </summary>
    internal static class AcoustIdKey
    {
        public const string MetadataName = "AcoustIdKey";

        private static readonly Lazy<string?> s_value = new(() => From(typeof(AcoustIdKey).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()));

        public static string? Value => s_value.Value;

        internal static string? From(IEnumerable<AssemblyMetadataAttribute> attributes) =>
            attributes.FirstOrDefault(a => a.Key == MetadataName)?.Value?.Trim() is { Length: > 0 } key ? key : null;
    }
}
