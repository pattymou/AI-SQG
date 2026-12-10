using System.Xml.Linq;

var root = args.Length == 1 ? Path.GetFullPath(args[0]) : FindRoot();
var allowed = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
{
    ["src/SharedKernel/AI.SQG.SharedKernel.csproj"] = [],
    ["src/Modules/Catalog/Domain/AI.SQG.Catalog.Domain.csproj"] = ["src/SharedKernel/AI.SQG.SharedKernel.csproj"],
    ["src/Modules/Catalog/Contracts/AI.SQG.Catalog.Contracts.csproj"] = ["src/SharedKernel/AI.SQG.SharedKernel.csproj"],
    ["src/Modules/Design/Domain/AI.SQG.Design.Domain.csproj"] = ["src/SharedKernel/AI.SQG.SharedKernel.csproj"],
    ["src/Modules/Design/Contracts/AI.SQG.Design.Contracts.csproj"] = ["src/SharedKernel/AI.SQG.SharedKernel.csproj"],
    ["src/Modules/Reviews/Domain/AI.SQG.Reviews.Domain.csproj"] = ["src/SharedKernel/AI.SQG.SharedKernel.csproj"],
    ["src/Modules/Reviews/Contracts/AI.SQG.Reviews.Contracts.csproj"] = ["src/SharedKernel/AI.SQG.SharedKernel.csproj"],
    ["src/Modules/Governance/Domain/AI.SQG.Governance.Domain.csproj"] = ["src/SharedKernel/AI.SQG.SharedKernel.csproj"],
    ["src/Modules/Governance/Contracts/AI.SQG.Governance.Contracts.csproj"] = ["src/SharedKernel/AI.SQG.SharedKernel.csproj"],
    ["src/Adapters/Abstractions/AI.SQG.Adapters.Abstractions.csproj"] = ["src/SharedKernel/AI.SQG.SharedKernel.csproj"],
    ["src/Modules/Catalog/Application/AI.SQG.Catalog.Application.csproj"] = ["src/Modules/Catalog/Domain/AI.SQG.Catalog.Domain.csproj", "src/Modules/Catalog/Contracts/AI.SQG.Catalog.Contracts.csproj"],
    ["src/Modules/Design/Application/AI.SQG.Design.Application.csproj"] = ["src/Modules/Design/Domain/AI.SQG.Design.Domain.csproj", "src/Modules/Design/Contracts/AI.SQG.Design.Contracts.csproj", "src/Modules/Catalog/Contracts/AI.SQG.Catalog.Contracts.csproj", "src/Adapters/Abstractions/AI.SQG.Adapters.Abstractions.csproj"],
    ["src/Modules/Reviews/Application/AI.SQG.Reviews.Application.csproj"] = ["src/Modules/Reviews/Domain/AI.SQG.Reviews.Domain.csproj", "src/Modules/Reviews/Contracts/AI.SQG.Reviews.Contracts.csproj", "src/Modules/Catalog/Contracts/AI.SQG.Catalog.Contracts.csproj", "src/Modules/Design/Contracts/AI.SQG.Design.Contracts.csproj", "src/Modules/Governance/Contracts/AI.SQG.Governance.Contracts.csproj", "src/Adapters/Abstractions/AI.SQG.Adapters.Abstractions.csproj"],
    ["src/Modules/Governance/Application/AI.SQG.Governance.Application.csproj"] = ["src/Modules/Governance/Domain/AI.SQG.Governance.Domain.csproj", "src/Modules/Governance/Contracts/AI.SQG.Governance.Contracts.csproj", "src/Modules/Reviews/Contracts/AI.SQG.Reviews.Contracts.csproj"],
    ["src/Adapters/Disabled/AI.SQG.Adapters.Disabled.csproj"] = ["src/Adapters/Abstractions/AI.SQG.Adapters.Abstractions.csproj"],
    ["src/AI.SQG.Host/AI.SQG.Host.csproj"] = ["src/Modules/Catalog/Application/AI.SQG.Catalog.Application.csproj", "src/Modules/Design/Application/AI.SQG.Design.Application.csproj", "src/Modules/Reviews/Application/AI.SQG.Reviews.Application.csproj", "src/Modules/Governance/Application/AI.SQG.Governance.Application.csproj", "src/Adapters/Disabled/AI.SQG.Adapters.Disabled.csproj"],
    ["tests/AI.SQG.Core.Tests/AI.SQG.Core.Tests.csproj"] = ["src/Modules/Catalog/Domain/AI.SQG.Catalog.Domain.csproj", "src/Modules/Catalog/Contracts/AI.SQG.Catalog.Contracts.csproj", "src/Modules/Design/Domain/AI.SQG.Design.Domain.csproj", "src/Modules/Reviews/Domain/AI.SQG.Reviews.Domain.csproj", "src/Modules/Governance/Domain/AI.SQG.Governance.Domain.csproj", "src/Adapters/Disabled/AI.SQG.Adapters.Disabled.csproj"],
    ["tests/AI.SQG.Architecture.Tests/AI.SQG.Architecture.Tests.csproj"] = []
};
List<string> Inspect(string basePath)
{
    var errors = new List<string>();
    var projects = new[] { "src", "tests" }.SelectMany(folder =>
        Directory.GetFiles(Path.Combine(basePath, folder), "*.csproj", SearchOption.AllDirectories)).ToArray();
    var found = projects.Select(p => Path.GetRelativePath(basePath, p).Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
    foreach (var expected in allowed.Keys)
        if (!found.Contains(expected)) errors.Add("Missing project: " + expected);
    foreach (var path in projects)
    {
        var key = Path.GetRelativePath(basePath, path).Replace('\\', '/');
        if (!allowed.TryGetValue(key, out var dependencies)) { errors.Add("Unregistered project: " + key); continue; }
        var doc = XDocument.Load(path);
        if (doc.Descendants().Any(e => e.Name.LocalName is "Reference" or "FrameworkReference" || e.Name.LocalName=="PackageReference" && !(
            (key=="src/Adapters/Disabled/AI.SQG.Adapters.Disabled.csproj" && (string?)e.Attribute("Include")=="PdfPig" && (string?)e.Attribute("Version")=="[0.1.16]") ||
            (key=="src/AI.SQG.Host/AI.SQG.Host.csproj" && (((string?)e.Attribute("Include")=="Microsoft.AspNetCore.Authentication.OpenIdConnect" && (string?)e.Attribute("Version")=="[10.0.16]") || ((string?)e.Attribute("Include")=="Microsoft.Bcl.Cryptography" && (string?)e.Attribute("Version")=="[10.0.16]"))))))
            errors.Add("Unapproved package/assembly/framework reference: " + key);
        var actual = doc.Descendants("ProjectReference").Select(e =>
            Path.GetRelativePath(basePath, Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, (string?)e.Attribute("Include") ?? ""))).Replace('\\', '/')).ToArray();
        if (actual.Length != dependencies.Length || !actual.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(dependencies))
            errors.Add("Dependency boundary violation: " + key);
    }
    return errors;
}
var violations = Inspect(root);
foreach (var violation in violations) Console.WriteLine("FAIL " + violation);
if (violations.Count > 0) return 1;
Console.WriteLine($"PASS Exact dependency graph: {allowed.Count} projects; only pinned PdfPig 0.1.16 in local document Adapter and pinned Microsoft.AspNetCore.Authentication.OpenIdConnect 10.0.16 and Microsoft.Bcl.Cryptography 10.0.16 in Host; no other packages or direct assembly references.");
// Negative fixtures contain only csproj text. No external project is loaded or executed.
var fixture = Path.Combine(Path.GetTempPath(), "ai-sqg-architecture-" + Guid.NewGuid().ToString("N"));
try
{
    foreach (var key in allowed.Keys)
    {
        var target = Path.Combine(fixture, key);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(Path.Combine(root, key), target);
    }
    var shared = Path.Combine(fixture, "src/SharedKernel/AI.SQG.SharedKernel.csproj");
    var doc = XDocument.Load(shared);
    doc.Root!.Add(new XElement("ItemGroup", new XElement("ProjectReference",
        new XAttribute("Include", "../Modules/Reviews/Domain/AI.SQG.Reviews.Domain.csproj"))));
    doc.Save(shared);
    if (!Inspect(fixture).Any(e => e.Contains("Dependency boundary violation"))) throw new Exception("Illegal dependency was not detected.");
    Console.WriteLine("PASS Negative fixture: SharedKernel -> Reviews.Domain rejected.");
    File.Copy(Path.Combine(root, "src/SharedKernel/AI.SQG.SharedKernel.csproj"), shared, true);
    doc = XDocument.Load(shared);
    doc.Root!.Add(new XElement("ItemGroup", new XElement("PackageReference",
        new XAttribute("Include", "Unapproved.Fixture"), new XAttribute("Version", "1.0.0"))));
    doc.Save(shared);
    if (!Inspect(fixture).Any(e => e.Contains("Unapproved package"))) throw new Exception("Unapproved package was not detected.");
    Console.WriteLine("PASS Negative fixture: unapproved package rejected.");
    File.Copy(Path.Combine(root,"src/SharedKernel/AI.SQG.SharedKernel.csproj"),shared,true);
    doc=XDocument.Load(shared);
    doc.Root!.Add(new XElement("ItemGroup",new XElement("PackageReference",new XAttribute("Include","PdfPig"),new XAttribute("Version","[0.1.16]"))));doc.Save(shared);
    if(!Inspect(fixture).Any(e=>e.Contains("Unapproved package")))throw new Exception("PDF package escaped Adapter boundary.");
    Console.WriteLine("PASS Negative fixture: PDF dependency outside Adapter rejected.");
    File.Copy(Path.Combine(root,"src/SharedKernel/AI.SQG.SharedKernel.csproj"),shared,true);
    var adapter=Path.Combine(fixture,"src/Adapters/Disabled/AI.SQG.Adapters.Disabled.csproj");
    doc=XDocument.Load(adapter);doc.Descendants("PackageReference").Single().SetAttributeValue("Version","0.1.*");doc.Save(adapter);
    if(!Inspect(fixture).Any(e=>e.Contains("Unapproved package")))throw new Exception("Unpinned PDF version accepted.");
    Console.WriteLine("PASS Negative fixture: unpinned PDF dependency rejected.");
}
finally
{
    // Only remove the unique, verified fixture under the system temp directory.
    var tempRoot = Path.GetFullPath(Path.GetTempPath());
    var resolved = Path.GetFullPath(fixture);
    if (!resolved.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) ||
        !Path.GetFileName(resolved).StartsWith("ai-sqg-architecture-", StringComparison.Ordinal))
        throw new InvalidOperationException("Unsafe fixture cleanup path.");
    Directory.Delete(resolved, true);
}
Console.WriteLine("Architecture: 7/7 checks passed.");
return 0;

static string FindRoot()
{
    var current = new DirectoryInfo(Directory.GetCurrentDirectory());
    while (current is not null)
    {
        if (File.Exists(Path.Combine(current.FullName, "AI-SQG.sln"))) return current.FullName;
        current = current.Parent;
    }
    throw new DirectoryNotFoundException("Run inside AI-SQG or pass the repository root.");
}
