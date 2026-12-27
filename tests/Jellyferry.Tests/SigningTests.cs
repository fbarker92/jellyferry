using System.IO;
using Jellyferry.Core;
using Xunit;

namespace Jellyferry.Tests;

public class SigningTests
{
    private readonly UrlSigner _signer = new(new byte[32]);

    [Fact]
    public void OwnSignatureIsAccepted() => Assert.True(_signer.Verify("rd-A-1", _signer.Sign("rd-A-1")));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("é")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000")]
    public void OtherSignatureIsRejected(string? signature) => Assert.False(_signer.Verify("rd-A-1", signature));

    [Fact]
    public void SignatureOfAnotherFileIsRejected() => Assert.False(_signer.Verify("rd-A-2", _signer.Sign("rd-A-1")));

    [Fact]
    public void KeySurvivesRestart()
    {
        var folder = Directory.CreateTempSubdirectory("jellyferry").FullName;
        var path = Path.Combine(folder, "sub", "signing.key");
        Assert.Equal(SigningKeyFile.LoadOrCreate(path), SigningKeyFile.LoadOrCreate(path));
        Directory.Delete(folder, true);
    }
}
