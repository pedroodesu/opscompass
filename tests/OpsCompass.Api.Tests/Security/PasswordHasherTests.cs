using OpsCompass.Api.Security;

namespace OpsCompass.Api.Tests.Security;

public class PasswordHasherTests
{
    private readonly Argon2PasswordHasher _hasher = new();

    [Fact]
    public void Hash_ProducesAnArgon2idString()
    {
        var hash = _hasher.Hash("correct horse battery staple");

        Assert.StartsWith("$argon2id$", hash);
    }

    [Fact]
    public void Hash_DoesNotContainThePassword()
    {
        var hash = _hasher.Hash("correct horse battery staple");

        Assert.DoesNotContain("correct horse", hash);
    }

    [Fact]
    public void Verify_WithTheRightPassword_ReturnsTrue()
    {
        var hash = _hasher.Hash("correct horse battery staple");

        Assert.True(_hasher.Verify(hash, "correct horse battery staple"));
    }

    [Fact]
    public void Verify_WithAWrongPassword_ReturnsFalse()
    {
        var hash = _hasher.Hash("correct horse battery staple");

        Assert.False(_hasher.Verify(hash, "Correct horse battery staple"));
    }

    [Fact]
    public void Hash_OfTheSamePasswordTwice_DiffersBecauseOfTheSalt()
    {
        var first = _hasher.Hash("same password");
        var second = _hasher.Hash("same password");

        Assert.NotEqual(first, second);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-hash")]
    [InlineData("$argon2id$v=19$m=65536,t=3,p=1$broken$broken")]
    public void Verify_WithAMalformedHash_ReturnsFalseInsteadOfThrowing(string malformedHash)
    {
        Assert.False(_hasher.Verify(malformedHash, "any password"));
    }

    [Fact]
    public void Verify_WithAnEmptyPassword_ReturnsFalse()
    {
        var hash = _hasher.Hash("some password");

        Assert.False(_hasher.Verify(hash, string.Empty));
    }

    [Fact]
    public void Hash_WithAnEmptyPassword_Throws()
    {
        Assert.Throws<ArgumentException>(() => _hasher.Hash(string.Empty));
    }
}
