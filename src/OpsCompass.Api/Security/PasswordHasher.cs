using Isopoh.Cryptography.Argon2;

namespace OpsCompass.Api.Security;

/// <summary>Hashes and verifies passwords. The stored value is a self-describing string.</summary>
public interface IPasswordHasher
{
    /// <summary>Returns a salted hash of the password.</summary>
    string Hash(string password);

    /// <summary>True only when the password matches the stored hash. A malformed hash never matches.</summary>
    bool Verify(string passwordHash, string password);
}

/// <summary>
/// Argon2id with the library defaults. Argon2id is deliberately slow and memory-hungry, which makes
/// brute-force attacks expensive. The result looks like "$argon2id$v=19$m=...,t=...,p=...$salt$hash":
/// it carries the salt and the parameters, so the database only needs one column.
/// </summary>
public sealed class Argon2PasswordHasher : IPasswordHasher
{
    public string Hash(string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        return Argon2.Hash(password);
    }

    public bool Verify(string passwordHash, string password)
    {
        if (string.IsNullOrEmpty(passwordHash) || string.IsNullOrEmpty(password))
        {
            return false;
        }

        try
        {
            return Argon2.Verify(passwordHash, password);
        }
        catch (Exception)
        {
            // A corrupted or unsupported hash must fail closed: the login is simply refused.
            return false;
        }
    }
}
