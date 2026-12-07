using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace PayLink.Architecture.Tests;

public sealed class ModuleArchitectureTests
{
    private const string SharedContracts = "PayLink.BuildingBlocks.Contracts";
    private const string SharedInfrastructure = "PayLink.BuildingBlocks.Infrastructure";

    private static readonly Dictionary<string, string[]> AllowedModules = new()
    {
        ["PayLink.AccountsWallet"] = ["PayLink.Audit"],
        ["PayLink.Audit"] = [],
        ["PayLink.Payments"] = ["PayLink.AccountsWallet", "PayLink.Catalog", "PayLink.Integration",
            "PayLink.Fees", "PayLink.Fraud", "PayLink.Audit"],
        ["PayLink.Fraud"] = ["PayLink.AccountsWallet", "PayLink.Audit"],
        ["PayLink.Catalog"] = ["PayLink.Integration", "PayLink.Audit"],
        ["PayLink.Integration"] = ["PayLink.Audit"],
        ["PayLink.Fees"] = ["PayLink.Audit"],
        ["PayLink.Notifications"] = ["PayLink.AccountsWallet", "PayLink.Payments"],
        ["PayLink.Reconciliation"] = ["PayLink.Integration", "PayLink.Payments", "PayLink.Audit"]
    };

    [Fact]
    public void ProductionProjectsHaveTheExpectedLayoutAndAllowedAcyclicReferences()
    {
        var root = RepositoryRoot();
        var projects = ReadProductionProjects(root);
        var host = "PayLink.Api";
        var expected = AllowedModules.Keys.Concat([SharedContracts, SharedInfrastructure, host]).Order().ToArray();

        Assert.Equal(expected, projects.Keys.Order().ToArray());
        Assert.Empty(projects[SharedContracts]);
        Assert.Equal([SharedContracts], projects[SharedInfrastructure]);
        Assert.Equal(expected.Where(name => name != host).ToArray(), projects[host].Order().ToArray());

        var solution = XDocument.Load(Path.Combine(root, "PayLink.slnx"));
        var solutionProjects = solution.Descendants("Project")
            .Select(project => (string?)project.Attribute("Path"))
            .ToHashSet(StringComparer.Ordinal);

        foreach (var (module, allowedDependencies) in AllowedModules)
        {
            var folder = $"src/Modules/{module["PayLink.".Length..]}";
            Assert.Contains($"{folder}/{module}.csproj", solutionProjects);
            foreach (var layer in new[] { "Contracts", "Presentation", "Application", "Domain", "Infrastructure" })
            {
                Assert.True(Directory.Exists(Path.Combine(root, folder, layer)), $"Missing {folder}/{layer}");
            }

            Assert.Contains(SharedContracts, projects[module]);
            Assert.All(projects[module], dependency =>
                Assert.True(dependency is SharedContracts or SharedInfrastructure || allowedDependencies.Contains(dependency),
                    $"{module} may not reference {dependency}."));
        }

        foreach (var project in projects.Keys)
        {
            CheckForCycles(project, projects, []);
        }
    }

    [Fact]
    public void ModulesUseOnlyDirectlyReferencedForeignContracts()
    {
        var projects = ReadProductionProjects(RepositoryRoot());
        foreach (var (module, allowedDependencies) in AllowedModules)
        {
            var assembly = Assembly.Load(module);
            using var stream = File.OpenRead(assembly.Location);
            using var executable = new PEReader(stream);
            var metadata = executable.GetMetadataReader();

            foreach (var handle in metadata.TypeReferences)
            {
                var reference = metadata.GetTypeReference(handle);
                while (reference.ResolutionScope.Kind == HandleKind.TypeReference)
                {
                    reference = metadata.GetTypeReference((TypeReferenceHandle)reference.ResolutionScope);
                }

                if (reference.ResolutionScope.Kind != HandleKind.AssemblyReference)
                {
                    continue;
                }

                var owner = metadata.GetString(metadata.GetAssemblyReference(
                    (AssemblyReferenceHandle)reference.ResolutionScope).Name);
                if (!AllowedModules.ContainsKey(owner) || owner == module)
                {
                    continue;
                }

                var targetNamespace = metadata.GetString(reference.Namespace);
                Assert.True(allowedDependencies.Contains(owner) && projects[module].Contains(owner) &&
                    IsContractNamespace(owner, targetNamespace),
                    $"{module} uses {targetNamespace}.{metadata.GetString(reference.Name)} ({owner}).");
            }
        }
    }

    [Fact]
    public void PublicModuleSurfacesExposeContractsAndHostRegistration()
    {
        foreach (var module in AllowedModules.Keys)
        {
            var assembly = Assembly.Load(module);
            var moduleTests = module == "PayLink.Integration" ? module + ".Module.Tests" : module + ".Tests";
            Assert.All(assembly.GetCustomAttributes<InternalsVisibleToAttribute>(), friend =>
            {
                var friendName = friend.AssemblyName.Split(',')[0];
                Assert.True(friendName == moduleTests ||
                    (module == "PayLink.Integration" && friendName == "PayLink.Testing"),
                    $"Unexpected friend assembly {friendName} for {module}.");
            });
            foreach (var type in assembly.GetExportedTypes())
            {
                if (type.FullName == module + ".ModuleRegistration")
                {
                    Assert.True(type.IsAbstract && type.IsSealed);
                    continue;
                }

                Assert.True(IsContractNamespace(module, type.Namespace), $"Unexpected public type {type.FullName}.");
                AssertContractType(module, type.BaseType);
                foreach (var implementedInterface in type.GetInterfaces())
                {
                    AssertContractType(module, implementedInterface);
                }
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance |
                    BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    AssertContractType(module, method.ReturnType);
                    Assert.All(method.GetParameters(), parameter => AssertContractType(module, parameter.ParameterType));
                }
                foreach (var constructor in type.GetConstructors())
                {
                    Assert.All(constructor.GetParameters(), parameter => AssertContractType(module, parameter.ParameterType));
                }
                foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance |
                    BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    AssertContractType(module, field.FieldType);
                }
            }
        }
    }

    private static bool IsContractNamespace(string module, string? targetNamespace) =>
        targetNamespace == module + ".Contracts" ||
        targetNamespace?.StartsWith(module + ".Contracts.", StringComparison.Ordinal) == true;

    private static void AssertContractType(string module, Type? type)
    {
        if (type is null || type.IsGenericParameter)
        {
            return;
        }

        if (type.HasElementType)
        {
            AssertContractType(module, type.GetElementType());
            return;
        }

        var owner = type.Assembly.GetName().Name!;
        var permitted = owner is SharedContracts or "System.Private.CoreLib" ||
            owner.StartsWith("System.", StringComparison.Ordinal) ||
            ((module == owner || AllowedModules[module].Contains(owner)) && IsContractNamespace(owner, type.Namespace));
        Assert.True(permitted, $"{module} exposes {type} from {owner}.");

        foreach (var argument in type.GenericTypeArguments)
        {
            AssertContractType(module, argument);
        }
    }

    private static Dictionary<string, string[]> ReadProductionProjects(string root) =>
        Directory.EnumerateFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetFileNameWithoutExtension(path), path => XDocument.Load(path)
                .Descendants("ProjectReference")
                .Select(reference => Path.GetFileNameWithoutExtension(
                    ((string)reference.Attribute("Include")!).Replace('\\', '/')))
                .ToArray());

    private static void CheckForCycles(string project, Dictionary<string, string[]> projects, HashSet<string> path)
    {
        Assert.True(path.Add(project), $"Project reference cycle includes {project}.");
        foreach (var dependency in projects[project])
        {
            Assert.Contains(dependency, projects.Keys);
            CheckForCycles(dependency, projects, path);
        }
        path.Remove(project);
    }

    private static string RepositoryRoot()
    {
        foreach (var candidate in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (var directory = new DirectoryInfo(candidate); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "PayLink.slnx")))
                {
                    return directory.FullName;
                }
            }
        }

        throw new DirectoryNotFoundException("PayLink.slnx was not found above the test output or working directory.");
    }
}
