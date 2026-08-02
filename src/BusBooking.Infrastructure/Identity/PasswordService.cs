using BusBooking.Application.Identity;

namespace BusBooking.Infrastructure.Identity;

// BCrypt work factor 12 — OWASP recommended minimum as of 2024.
// Balances brute-force resistance against server CPU cost (~250 ms per hash at factor 12).
internal sealed class PasswordService : IPasswordService
{
    private const int WorkFactor = 12;            // 2^12 = 4096 rounds of hashing, which is a good balance between security and performance.

    public string Hash(string plaintext) =>
        BCrypt.Net.BCrypt.HashPassword(plaintext, WorkFactor);

    public bool Verify(string plaintext, string hash) =>        // used to verify the password entered by the user against the hashed password stored in the database.
        BCrypt.Net.BCrypt.Verify(plaintext, hash);      // converts plaintext password to hash and compares it with the stored hash. Returns true if they match, false otherwise.
}
