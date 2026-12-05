namespace UniDocs.Services
{
    public class SecurityService
    {
        public string HashPassword(string plainPassword)
        {
            return BCrypt.Net.BCrypt.HashPassword(plainPassword);
        }

        // Unknown accounts are checked against this hash, so response times do not reveal which emails exist.
        private static readonly string UnknownAccountHash = BCrypt.Net.BCrypt.HashPassword(Guid.NewGuid().ToString());

        public bool VerifyPassword(string plainPassword, string? hashedPassword)
        {
            return BCrypt.Net.BCrypt.Verify(plainPassword, hashedPassword ?? UnknownAccountHash);
        }
    }
}
