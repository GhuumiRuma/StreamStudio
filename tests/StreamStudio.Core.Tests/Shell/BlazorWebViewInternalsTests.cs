using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;
using StreamStudio.Core.Shell;

namespace StreamStudio.Core.Tests.Shell;

/// <summary>
/// The window takes BlazorWebView's own new-window handler off the browser by finding two private members by name
/// (<see cref="BlazorWebViewInternals"/>). Nothing else notices when a package update moves them: the window would only
/// say so in its log, and the page sandbox alone does not stop every new window. This reads the package the build uses
/// (its metadata, without loading it) and fails when they are gone, so that is found here and not by someone whose
/// windows open by themselves.
/// </summary>
public sealed class BlazorWebViewInternalsTests
{
    private const string Remedy = " The window can no longer take BlazorWebView's own new-window handler off (src/StreamStudio.App/Shell/WebViewNewWindowTakeover.cs)."
        + " Update BlazorWebViewInternals and the takeover for this package, or the page sandbox is all that is left to stop new windows.";

    [Fact]
    public void TheControlStillKeepsItsManagerInAPrivateInstanceField()
    {
        using var package = Package.Open();
        var field = package.Metadata.GetFieldDefinition(package.Field(BlazorWebViewInternals.ControlType, BlazorWebViewInternals.ManagerField));

        Assert.NotEqual(FieldAttributes.Public, field.Attributes & FieldAttributes.FieldAccessMask);
        Assert.False(field.Attributes.HasFlag(FieldAttributes.Static), $"{BlazorWebViewInternals.ManagerField} is static now." + Remedy);
    }

    [Fact]
    public void TheManagerStillHasItsNewWindowHandlerAsAPrivateInstanceMethodShapedLikeAnEventHandler()
    {
        using var package = Package.Open();
        var method = package.Metadata.GetMethodDefinition(package.Method(BlazorWebViewInternals.ManagerType, BlazorWebViewInternals.NewWindowHandler));

        Assert.NotEqual(MethodAttributes.Public, method.Attributes & MethodAttributes.MemberAccessMask);
        Assert.False(method.Attributes.HasFlag(MethodAttributes.Static), $"{BlazorWebViewInternals.NewWindowHandler} is static now." + Remedy);

        var signature = package.Metadata.GetBlobReader(method.Signature);
        Assert.False(signature.ReadSignatureHeader().IsGeneric, $"{BlazorWebViewInternals.NewWindowHandler} is generic now." + Remedy);
        Assert.Equal(2, signature.ReadCompressedInteger());
        Assert.Equal(SignatureTypeCode.Void, signature.ReadSignatureTypeCode());
        Assert.Equal(SignatureTypeCode.Object, signature.ReadSignatureTypeCode());
        Assert.Equal(SignatureTypeCode.TypeHandle, signature.ReadSignatureTypeCode());
        Assert.Equal("Microsoft.Web.WebView2.Core.CoreWebView2NewWindowRequestedEventArgs", package.NameOf(signature.ReadTypeHandle()));
    }

    [Fact]
    public void TheManagerStillAddsThatHandlerToTheBrowserAsAMethodGroupSoAMatchingDelegateTakesItOff()
    {
        using var package = Package.Open();
        var handler = package.Method(BlazorWebViewInternals.ManagerType, BlazorWebViewInternals.NewWindowHandler);

        var makers = package.MethodsThatTakeTheAddressOf(handler);

        Assert.True(makers.Count > 0, $"No method of the package makes a delegate of {BlazorWebViewInternals.NewWindowHandler} any more (a lambda around it would never match the one the window makes)." + Remedy);
    }

    private sealed class Package : IDisposable
    {
        private readonly PEReader _reader;

        private Package(PEReader reader)
        {
            _reader = reader;
            Metadata = reader.GetMetadataReader();
        }

        public MetadataReader Metadata { get; }

        public static Package Open()
        {
            var path = Find();
            return new Package(new PEReader(File.OpenRead(path)));
        }

        public FieldDefinitionHandle Field(string typeName, string name)
        {
            var handle = Type(typeName).GetFields().SingleOrDefault(h => Metadata.GetString(Metadata.GetFieldDefinition(h).Name) == name);
            if (handle.IsNil) Assert.Fail($"{typeName} has no field called {name} any more." + Remedy);
            return handle;
        }

        public MethodDefinitionHandle Method(string typeName, string name)
        {
            var handles = Type(typeName).GetMethods().Where(h => Metadata.GetString(Metadata.GetMethodDefinition(h).Name) == name).ToList();
            if (handles.Count != 1) Assert.Fail($"{typeName} has {handles.Count} methods called {name}, and the window needs exactly one." + Remedy);
            return handles[0];
        }

        public string NameOf(EntityHandle handle) => handle.Kind switch
        {
            HandleKind.TypeReference => Join(Metadata.GetTypeReference((TypeReferenceHandle)handle).Namespace, Metadata.GetTypeReference((TypeReferenceHandle)handle).Name),
            HandleKind.TypeDefinition => Join(Metadata.GetTypeDefinition((TypeDefinitionHandle)handle).Namespace, Metadata.GetTypeDefinition((TypeDefinitionHandle)handle).Name),
            _ => handle.Kind.ToString(),
        };

        /// <summary>The methods whose code takes the address of <paramref name="target"/> (ldftn), which is how a method group becomes a delegate.</summary>
        public List<string> MethodsThatTakeTheAddressOf(MethodDefinitionHandle target)
        {
            var token = MetadataTokens.GetToken((EntityHandle)target);
            byte[] ldftn = [0xFE, 0x06, (byte)token, (byte)(token >> 8), (byte)(token >> 16), (byte)(token >> 24)];
            var makers = new List<string>();
            foreach (var typeHandle in Metadata.TypeDefinitions)
            {
                var type = Metadata.GetTypeDefinition(typeHandle);
                foreach (var methodHandle in type.GetMethods())
                {
                    var method = Metadata.GetMethodDefinition(methodHandle);
                    if (method.RelativeVirtualAddress == 0) continue;
                    var code = _reader.GetMethodBody(method.RelativeVirtualAddress).GetILBytes();
                    if (code is not null && code.AsSpan().IndexOf(ldftn) >= 0) makers.Add($"{NameOf(typeHandle)}.{Metadata.GetString(method.Name)}");
                }
            }

            return makers;
        }

        public void Dispose() => _reader.Dispose();

        private TypeDefinition Type(string fullName)
        {
            foreach (var handle in Metadata.TypeDefinitions)
            {
                if (NameOf(handle) == fullName) return Metadata.GetTypeDefinition(handle);
            }

            Assert.Fail($"The package has no type called {fullName} any more." + Remedy);
            throw new InvalidOperationException();
        }

        private string Join(StringHandle ns, StringHandle name)
        {
            var space = Metadata.GetString(ns);
            return space.Length == 0 ? Metadata.GetString(name) : $"{space}.{Metadata.GetString(name)}";
        }

        /// <summary>The package's assembly in the NuGet cache, at the version the build asks for in Directory.Packages.props.</summary>
        private static string Find()
        {
            var root = FindRepoRoot();
            var version = XDocument.Load(Path.Combine(root, "Directory.Packages.props")).Descendants("PackageVersion")
                .Single(e => (string?)e.Attribute("Include") == BlazorWebViewInternals.PackageId).Attribute("Version")!.Value;
            var cache = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
            if (string.IsNullOrWhiteSpace(cache)) cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
            var lib = Path.Combine(cache, BlazorWebViewInternals.PackageId.ToLowerInvariant(), version, "lib");
            var found = Directory.Exists(lib)
                ? Directory.EnumerateFiles(lib, BlazorWebViewInternals.PackageId + ".dll", SearchOption.AllDirectories).Order(StringComparer.Ordinal).LastOrDefault()
                : null;
            if (found is null) Assert.Fail($"{BlazorWebViewInternals.PackageId} {version} is not in {lib}. Build StreamStudio.slnx first so the packages are restored, or set NUGET_PACKAGES to the folder they are in.");
            return found;
        }

        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "StreamStudio.slnx"))) return dir.FullName;
                dir = dir.Parent;
            }

            throw new InvalidOperationException("Could not find StreamStudio.slnx above the test output folder.");
        }
    }
}
