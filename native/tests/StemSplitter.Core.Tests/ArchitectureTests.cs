using System.Reflection;
using System.Runtime.CompilerServices;

namespace StemSplitter.Core.Tests;

/// <summary>
/// The dependency rules from native/README.md, enforced so a violation fails the build instead of a review.
/// Assemblies are loaded by name from the test output folder, so these tests do not depend on what the
/// compiler chose to keep as a reference.
/// </summary>
public class ArchitectureTests
{
    private static readonly string[] BannedInCore =
    {
        "Avalonia", "CommunityToolkit",
        // native runtimes the engines or shims might use
        "Microsoft.ML.OnnxRuntime", "OnnxRuntime", "TorchSharp", "libtorch", "Microsoft.ML.", "Mlx", "CoreML",
    };

    private static Assembly Load(string name) => Assembly.Load(name);

    /// <summary>Every assembly reachable from <paramref name="root"/> through references, by simple name.</summary>
    private static HashSet<string> ReferencedClosure(Assembly root)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<Assembly>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            foreach (var reference in queue.Dequeue().GetReferencedAssemblies())
            {
                if (reference.Name is null || !seen.Add(reference.Name)) continue;
                try { queue.Enqueue(Assembly.Load(reference)); }
                catch (FileNotFoundException) { /* named but not shipped; the name is already recorded */ }
            }
        }
        return seen;
    }

    [Fact]
    public void Core_references_no_ui_or_native_runtime_package()
    {
        var closure = ReferencedClosure(Load("StemSplitter.Core"));
        var offenders = closure.Where(n => BannedInCore.Any(b => n.StartsWith(b, StringComparison.OrdinalIgnoreCase))).ToList();
        Assert.True(offenders.Count == 0, "Core must stay free of UI and native packages, found: " + string.Join(", ", offenders));
    }

    [Fact]
    public void ViewModels_reference_no_avalonia()
    {
        var closure = ReferencedClosure(Load("StemSplitter.ViewModels"));
        var offenders = closure.Where(n => n.StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.True(offenders.Count == 0, "ViewModels must not reference Avalonia, found: " + string.Join(", ", offenders));
    }

    [Theory]
    [InlineData("StemSplitter.Core", new string[0])]
    [InlineData("StemSplitter.Engine.Python", new[] { "StemSplitter.Core" })]
    [InlineData("StemSplitter.Engine.Native", new[] { "StemSplitter.Core" })]
    [InlineData("StemSplitter.Engine.Onnx", new[] { "StemSplitter.Core" })]
    [InlineData("StemSplitter.Platform", new[] { "StemSplitter.Core" })]
    [InlineData("StemSplitter.Hosting", new[] { "StemSplitter.Core", "StemSplitter.Platform", "StemSplitter.Engine.Python", "StemSplitter.Engine.Native", "StemSplitter.Engine.Onnx" })]
    [InlineData("StemSplitter.ViewModels", new[] { "StemSplitter.Core" })]
    [InlineData("StemSplitter.App", new[] { "StemSplitter.Core", "StemSplitter.ViewModels", "StemSplitter.Hosting" })]
    [InlineData("stem-splitter", new[] { "StemSplitter.Core", "StemSplitter.Hosting" })]
    public void Project_references_follow_the_dependency_rules(string assembly, string[] allowed)
    {
        // Core is allowed in everything that sees it transitively (types flow through public signatures).
        var direct = Load(assembly).GetReferencedAssemblies()
            .Select(r => r.Name!)
            .Where(n => n.StartsWith("StemSplitter.", StringComparison.Ordinal))
            .ToList();
        var forbidden = direct.Where(n => !allowed.Contains(n)).ToList();
        Assert.True(forbidden.Count == 0, $"{assembly} may reference only [{string.Join(", ", allowed)}] but references [{string.Join(", ", forbidden)}]");
    }

    [Theory]
    [InlineData("StemSplitter.Core")]
    [InlineData("StemSplitter.Hosting")]
    public void No_static_mutable_state(string assembly)
    {
        const BindingFlags all = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var offenders = new List<string>();
        foreach (var type in Load(assembly).GetTypes())
        {
            if (type.GetCustomAttribute<CompilerGeneratedAttribute>() is not null) continue;
            foreach (var field in type.GetFields(all))
            {
                if (field.IsInitOnly || field.IsLiteral) continue;
                if (field.GetCustomAttribute<CompilerGeneratedAttribute>() is not null) continue;
                offenders.Add($"{type.FullName}.{field.Name} (static field is not readonly)");
            }
            foreach (var property in type.GetProperties(all))
            {
                if (property.SetMethod is not null)
                    offenders.Add($"{type.FullName}.{property.Name} (static property has a setter)");
            }
        }
        Assert.True(offenders.Count == 0, "Static mutable state is not allowed:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void App_defines_no_service_manager_or_engine_types()
    {
        var offenders = Load("StemSplitter.App").GetTypes()
            .Where(t => t.GetCustomAttribute<CompilerGeneratedAttribute>() is null)
            .Select(t => t.Name)
            .Where(n => n.EndsWith("Service", StringComparison.Ordinal)
                     || n.EndsWith("Manager", StringComparison.Ordinal)
                     || n.EndsWith("Engine", StringComparison.Ordinal))
            .ToList();
        Assert.True(offenders.Count == 0, "Logic belongs in Core; the head holds views only. Found: " + string.Join(", ", offenders));
    }
}
