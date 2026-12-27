using Crew.Core.Phone;

namespace Crew.Core.Tests;

public class PhoneSecretsTests
{
    [Fact]
    public void Every_env_file_of_a_project_is_read_and_only_secrets_are_kept()
    {
        var repo = Directory.CreateTempSubdirectory("crew-secrets").FullName;
        try
        {
            void Put(string path, string text) { var at = Path.Combine(repo, path); Directory.CreateDirectory(Path.GetDirectoryName(at)!); File.WriteAllText(at, text); }
            Put(".env", "API_KEY=top-secret-1\nMODE=production\nNAME=My shop\nDB=postgres://sara:open-sesame@db/shop\n");
            Put("server/.env.local", "SESSION=a1b2c3d4e5f6a7b8c9d0e1\nDEBUG_TOKEN=true\n");
            Put(".env.example", "API_KEY=put-yours-here\n");
            Put("node_modules/x/.env", "API_KEY=somebody-elses\n");
            Assert.Equal(["a1b2c3d4e5f6a7b8c9d0e1", "postgres://sara:open-sesame@db/shop", "top-secret-1"], PhoneSecrets.Of(repo).Order(StringComparer.Ordinal));
            Assert.Empty(PhoneSecrets.Of(Path.Combine(repo, "not there")));
        }
        finally { Directory.Delete(repo, true); }
    }
}
