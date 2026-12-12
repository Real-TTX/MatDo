using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MatDo.Data;
using MatDo.Tests.Platform;

namespace MatDo.Tests.Product;

/// <summary>
/// The rules against ways back of MatDesign docs/PRODUCT-MODULES.md section 1a, as far as they live in MatDo's repository (rules 1, 2 and 4 are MatCloud's
/// tests): the product knows nothing of a host (rule 3), the standalone MatDo takes the product as a project (rule 5) and has no line for MatCloud (rule 6),
/// and the product's business layer and data never touch the request (section 1a, "never HttpContext below the pages").
/// </summary>
public sealed partial class ArchitectureTests
{
    private static readonly Assembly Product = typeof(MatDoDb).Assembly;

    private static readonly Assembly Shell = typeof(Program).Assembly;

    /// <summary>Rule 3: MatDo.Web references nothing of MatCloud at all (not even the contract), nor the standalone shell or its platform package.</summary>
    [Fact]
    public void The_product_references_no_host()
    {
        var references = Product.GetReferencedAssemblies().Select(a => a.Name!).ToList();
        Assert.DoesNotContain(references, r => r.StartsWith("MatCloud", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Shell.GetName().Name, references);
        Assert.DoesNotContain(references, r => r.StartsWith("MatPlatform", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("MatDo.Domain", references);

        // and its project file says the same
        var project = XDocument.Load(Path.Combine(Repo.Root, "src", "MatDo.Web", "MatDo.Web.csproj"));
        var refs = project.Descendants().Where(e => e.Name.LocalName is "ProjectReference" or "PackageReference").Select(e => (string)e.Attribute("Include")!).ToList();
        Assert.DoesNotContain(refs, r => r.Contains("MatCloud", StringComparison.OrdinalIgnoreCase));
        Assert.Equal([@"..\MatDo.Domain\MatDo.Domain.csproj"], refs.Where(r => r.EndsWith(".csproj", StringComparison.Ordinal)));
    }

    /// <summary>Rule 3 (adapter): once there is MatDo.CloudModule, it references nothing of MatCloud but the contract MatCloud.Modules, and that only for the build.</summary>
    [Fact]
    public void The_adapter_references_nothing_of_MatCloud_but_the_contract()
    {
        var file = Path.Combine(Repo.Root, "src", "MatDo.CloudModule", "MatDo.CloudModule.csproj");
        if (!File.Exists(file))
        {
            return;
        }

        var project = XDocument.Load(file);
        var refs = project.Descendants().Where(e => e.Name.LocalName is "ProjectReference" or "PackageReference").ToList();
        var matcloud = refs.Where(e => ((string)e.Attribute("Include")!).Contains("MatCloud", StringComparison.OrdinalIgnoreCase)).ToList();
        var contract = Assert.Single(matcloud);
        Assert.Equal("MatCloud.Modules", (string)contract.Attribute("Include")!);
        Assert.Equal("all", (string?)contract.Attribute("PrivateAssets") ?? contract.Elements().FirstOrDefault(e => e.Name.LocalName == "PrivateAssets")?.Value);
    }

    /// <summary>Rule 5: the standalone MatDo takes MatDo.Web as a project (always the product of the same commit), never as a package; the adapter not at all.</summary>
    [Fact]
    public void The_standalone_MatDo_takes_the_product_as_a_project()
    {
        var project = XDocument.Load(Path.Combine(Repo.Root, "src", "MatDo", "MatDo.csproj"));
        var projects = project.Descendants().Where(e => e.Name.LocalName == "ProjectReference").Select(e => (string)e.Attribute("Include")!).ToList();
        var packages = project.Descendants().Where(e => e.Name.LocalName == "PackageReference").Select(e => (string)e.Attribute("Include")!).ToList();
        Assert.Contains(@"..\MatDo.Web\MatDo.Web.csproj", projects);
        Assert.DoesNotContain(packages, p => p.StartsWith("MatDo.", StringComparison.Ordinal));
        Assert.DoesNotContain(projects, p => p.Contains("CloudModule", StringComparison.Ordinal));
        Assert.Contains(Shell.GetReferencedAssemblies(), a => a.Name == "MatDo.Web");
    }

    /// <summary>Rule 6: the standalone MatDo has no line for MatCloud – no reference, no word in its code, its pages, its settings or its project file.</summary>
    [Fact]
    public void The_standalone_MatDo_has_no_line_for_MatCloud()
    {
        Assert.DoesNotContain(Shell.GetReferencedAssemblies(), a => a.Name!.StartsWith("MatCloud", StringComparison.OrdinalIgnoreCase) || a.Name == "MatDo.CloudModule");
        var lines = SourceFiles(Path.Combine(Repo.Root, "src", "MatDo"), ".cs", ".cshtml", ".json", ".csproj", ".js")
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (File: f, Line: i + 1, Text: line)))
            .Where(l => l.Text.Contains("MatCloud", StringComparison.OrdinalIgnoreCase))
            .Select(l => $"{Path.GetRelativePath(Repo.Root, l.File)}:{l.Line}")
            .ToList();
        Assert.Empty(lines);
    }

    /// <summary>
    /// Section 1a: the business layer and the data of MatDo.Web take who acts (DoActor), their storage (MatDoDb) and the host's answers (IDoHost) – never the
    /// request. Only the pages, their controls and the endpoints read it.
    /// </summary>
    [Fact]
    public void Below_the_pages_nothing_touches_the_request()
    {
        var offenders = new[] { "Services", "Data", "Hosting" }
            .SelectMany(folder => SourceFiles(Path.Combine(Repo.Root, "src", "MatDo.Web", folder), ".cs"))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (File: f, Line: i + 1, Text: line)))
            .Where(l => !l.Text.TrimStart().StartsWith("//", StringComparison.Ordinal) && RequestRegex().IsMatch(l.Text))
            .Select(l => $"{Path.GetRelativePath(Repo.Root, l.File)}:{l.Line}")
            .ToList();
        Assert.Empty(offenders);
    }

    /// <summary>The seam is MatDo's own: every service of the business layer is built from MatDo.Web's types, the domain and the framework only.</summary>
    [Fact]
    public void The_services_of_the_product_depend_only_on_the_product_and_the_framework()
    {
        var foreign = Product.GetTypes()
            .Where(t => t.Namespace?.StartsWith("MatDo.Services", StringComparison.Ordinal) == true && t.IsClass)
            .SelectMany(t => t.GetConstructors().SelectMany(c => c.GetParameters()).Select(p => (Type: t, p.ParameterType)))
            .Where(x => x.ParameterType.Assembly != Product
                        && x.ParameterType.Assembly != typeof(MatDo.Domain.Parsing.Recurrence).Assembly
                        && !(x.ParameterType.Namespace ?? string.Empty).StartsWith("Microsoft.", StringComparison.Ordinal)
                        && !(x.ParameterType.Namespace ?? string.Empty).StartsWith("System", StringComparison.Ordinal))
            .Select(x => $"{x.Type.Name}({x.ParameterType.FullName})")
            .ToList();
        Assert.Empty(foreign);
    }

    /// <summary>
    /// A page of the host at the path of a page of the product would silently win over the library's (rule 2 in MatCloud). In the standalone MatDo the shell's
    /// pages and MatDo.Web's never share a name, and MatDo.Web's are the product's pages, not the shell's.
    /// </summary>
    [Fact]
    public void The_shell_never_shadows_a_page_of_the_product()
    {
        var product = Hosting.MatDoWeb.PageNames;
        Assert.Contains("/Today", product);
        Assert.Contains("/Projects/View", product);
        Assert.Contains("/Teams/Putzplan", product);
        Assert.DoesNotContain("/Account/Login", product);
        Assert.DoesNotContain(product, p => p.StartsWith("/Admin", StringComparison.Ordinal));

        var shell = Directory.EnumerateFiles(Path.Combine(Repo.Root, "src", "MatDo", "Pages"), "*.cshtml", SearchOption.AllDirectories)
            .Select(f => "/" + Path.GetRelativePath(Path.Combine(Repo.Root, "src", "MatDo", "Pages"), f).Replace('\\', '/')[..^".cshtml".Length])
            .Where(p => !Path.GetFileName(p).StartsWith('_'))
            .ToList();
        Assert.Empty(shell.Intersect(product));
    }

    /// <summary>
    /// A host's own _ViewStart at /Pages/_ViewStart.cshtml hides a library's at the same path (MatCloud has one; its rule-2 test refuses a product's), so
    /// MatDo.Web has none: every page names MatDo's layout itself, which sits inside the host's (IDoHost.Layout).
    /// </summary>
    [Fact]
    public void Every_page_of_the_product_names_its_layout_and_the_product_has_no_ViewStart()
    {
        var pages = Path.Combine(Repo.Root, "src", "MatDo.Web", "Pages");
        Assert.Empty(Directory.EnumerateFiles(pages, "_ViewStart.cshtml", SearchOption.AllDirectories));
        var missing = Directory.EnumerateFiles(pages, "*.cshtml", SearchOption.AllDirectories)
            .Where(p => File.ReadLines(p).FirstOrDefault()?.StartsWith("@page", StringComparison.Ordinal) == true)
            .Where(p => !File.ReadAllText(p).Contains("Layout = \"_MatDoLayout\";", StringComparison.Ordinal))
            .Select(p => Path.GetRelativePath(pages, p))
            .ToList();
        Assert.Empty(missing);
    }

    private static IEnumerable<string> SourceFiles(string root, params string[] extensions)
        => Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}matui{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    [GeneratedRegex(@"\b(HttpContext|IHttpContextAccessor|HttpRequest|HttpResponse)\b(?!Exception)")]
    private static partial Regex RequestRegex();
}
