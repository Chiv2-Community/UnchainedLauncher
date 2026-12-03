using LanguageExt;
using UnchainedLauncher.Core.Services.Processes.Chivalry;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Processes;

public sealed class LaunchOptionsShapeTests {
    [Fact]
    public void OptionsContainOnlyDataEvenWhenAPropertyWouldBeIgnoredBySerializers() {
        var visited = new System.Collections.Generic.HashSet<Type>();
        Check(typeof(LaunchOptions));
        Check(typeof(ServerLaunchOptions));
        Check(typeof(DiscordIntegrationLaunchOptions));

        void Check(Type type) {
            if (!visited.Add(type) || type.IsPrimitive || type.IsEnum || type == typeof(string)) return;
            if (type.IsArray) {
                Check(type.GetElementType()!);
                return;
            }
            if (type.IsGenericType && type.GetGenericTypeDefinition() is var generic &&
                (generic == typeof(Option<>) || generic == typeof(Nullable<>) ||
                 generic == typeof(IEnumerable<>) || generic == typeof(IReadOnlyList<>))) {
                Check(type.GetGenericArguments()[0]);
                return;
            }
            Assert.True(type.GetMethod("<Clone>$") != null, $"Non-data type in launch options: {type}");
            foreach (var property in type.GetProperties()) Check(property.PropertyType);
        }
    }
}