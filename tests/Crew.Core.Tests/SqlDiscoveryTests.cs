using Crew.Core.Sql;
using Xunit;

namespace Crew.Core.Tests;

/// <summary>Databases named in a project's files (URLs, connection strings, compose, .env …): read, never connected to.</summary>
public class SqlDiscoveryTests
{
    [Fact]
    public void A_postgres_URL_with_an_escaped_password_and_sslmode()
    {
        var (c, password) = SqlUrls.Parse("postgresql+psycopg2://app:p%40ss%3Aword@db.example.com:5433/shop?sslmode=require")!.Value;

        Assert.Equal(SqlEngine.PostgreSql, c.Engine);
        Assert.Equal("db.example.com", c.Host);
        Assert.Equal(5433, c.Port);
        Assert.Equal("shop", c.Database);
        Assert.Equal("app", c.User);
        Assert.Equal("p@ss:word", password);
        Assert.Equal(SqlSsl.Require, c.Ssl);
    }

    [Fact]
    public void Other_engines_URLs()
    {
        var my = SqlUrls.Parse("mysql+pymysql://root@localhost/blog")!.Value;
        Assert.Equal((SqlEngine.MySql, "localhost", 0, "blog", "root"), (my.Info.Engine, my.Info.Host, my.Info.Port, my.Info.Database, my.Info.User));
        Assert.Null(my.Password);

        var ms = SqlUrls.Parse("jdbc:sqlserver://sql01:1444;databaseName=Sales;user=sa;password=Secret1")!.Value;
        Assert.Equal((SqlEngine.SqlServer, "sql01", 1444, "Sales", "sa"), (ms.Info.Engine, ms.Info.Host, ms.Info.Port, ms.Info.Database, ms.Info.User));
        Assert.Equal("Secret1", ms.Password);

        Assert.Equal("data/app.db", SqlUrls.Parse("sqlite:///data/app.db")!.Value.Info.Database);
        Assert.Equal(":memory:", SqlUrls.Parse("sqlite://")!.Value.Info.Database);
        Assert.Null(SqlUrls.Parse("redis://localhost:6379"));
        Assert.Null(SqlUrls.Parse("driver://user:pass@localhost/dbname"));
    }

    [Fact]
    public void ADO_NET_connection_strings_by_their_keys()
    {
        var pg = SqlUrls.ParseConnectionString("Host=pg;Port=5433;Database=shop;Username=app;Password=pw")!.Value;
        Assert.Equal((SqlEngine.PostgreSql, "pg", 5433, "shop", "app", "pw"), (pg.Info.Engine, pg.Info.Host, pg.Info.Port, pg.Info.Database, pg.Info.User, pg.Password));

        var ms = SqlUrls.ParseConnectionString("Server=tcp:sql01,1444;Initial Catalog=Sales;User ID=sa;Password=pw;Encrypt=True")!.Value;
        Assert.Equal((SqlEngine.SqlServer, "sql01", 1444, "Sales", "sa"), (ms.Info.Engine, ms.Info.Host, ms.Info.Port, ms.Info.Database, ms.Info.User));
        Assert.Equal(SqlSsl.Require, ms.Info.Ssl);

        var my = SqlUrls.ParseConnectionString("Server=localhost;Database=blog;Uid=root;Pwd=pw")!.Value;
        Assert.Equal(SqlEngine.MySql, my.Info.Engine);

        var lite = SqlUrls.ParseConnectionString("Data Source=App_Data/app.db")!.Value;
        Assert.Equal((SqlEngine.Sqlite, "App_Data/app.db"), (lite.Info.Engine, lite.Info.Database));

        Assert.Equal(SqlEngine.MySql, SqlUrls.ParseConnectionString("Server=db;Database=x;User=u", hint: "MySqlConnection")!.Value.Info.Engine);
        Assert.Null(SqlUrls.ParseConnectionString("just some text"));
    }

    [Fact]
    public void A_dotenv_file_s_URLs_and_split_variables()
    {
        const string env = """
            # local
            DB_USER=app
            DATABASE_URL="postgres://${DB_USER}:secret@localhost:5432/shop"
            DB_CONNECTION=mysql
            DB_HOST=127.0.0.1
            DB_PORT=3307
            DB_DATABASE=blog
            DB_USERNAME=blogger
            DB_PASSWORD='pa$$word'
            REDIS_URL=redis://localhost
            """;

        var found = SqlDiscovery.FromEnv(".env", env);

        Assert.Equal(2, found.Count);
        Assert.Equal(".env · DATABASE_URL", found[0].Source);
        Assert.Equal(("app", "shop", "secret"), (found[0].Connection.User, found[0].Connection.Database, found[0].Password));
        Assert.Equal(".env · DB_HOST", found[1].Source);
        Assert.Equal((SqlEngine.MySql, "127.0.0.1", 3307, "blog", "blogger"), (found[1].Connection.Engine, found[1].Connection.Host, found[1].Connection.Port, found[1].Connection.Database, found[1].Connection.User));
        Assert.Equal("pa$$word", found[1].Password);
    }

    [Fact]
    public void Compose_database_services_at_their_published_port()
    {
        const string compose = """
            version: "3.9"
            services:
              web:
                image: node:20
                ports: ["3000:3000"]
              db:
                image: postgres:16-alpine # the main one
                ports:
                  - "5433:5432"
                environment:
                  POSTGRES_USER: shop
                  POSTGRES_PASSWORD: ${PG_PASSWORD:-devpass}
                  POSTGRES_DB: shop_dev
              mysql:
                image: mariadb:11
                environment:
                  - MARIADB_ROOT_PASSWORD=rootpw
                  - MARIADB_DATABASE=legacy
              mssql:
                image: mcr.microsoft.com/mssql/server:2022-latest
                ports:
                  - 1433:1433
                environment:
                  MSSQL_SA_PASSWORD: "Str0ng!pw"
            volumes:
              data:
            """;

        var found = SqlDiscovery.FromCompose("docker-compose.yml", compose, new Dictionary<string, string> { ["PG_PASSWORD"] = "frometc" });

        Assert.Equal(3, found.Count);
        var pg = found[0];
        Assert.Equal("docker-compose.yml · db", pg.Source);
        Assert.Equal((SqlEngine.PostgreSql, "localhost", 5433, "shop_dev", "shop"), (pg.Connection.Engine, pg.Connection.Host, pg.Connection.Port, pg.Connection.Database, pg.Connection.User));
        Assert.Equal("frometc", pg.Password);
        Assert.Equal((SqlEngine.MySql, "root", "legacy", "rootpw"), (found[1].Connection.Engine, found[1].Connection.User, found[1].Connection.Database, found[1].Password));
        Assert.Equal((SqlEngine.SqlServer, 0, "sa", "Str0ng!pw"), (found[2].Connection.Engine, found[2].Connection.Port, found[2].Connection.User, found[2].Password));
        Assert.Equal("devpass", SqlDiscovery.FromCompose("c.yml", compose)[0].Password);
    }

    [Fact]
    public void Appsettings_connection_strings_alembic_and_Django()
    {
        const string appsettings = """
            {
              // comments are fine
              "ConnectionStrings": {
                "Default": "Server=(localdb)\\mssqllocaldb;Database=Crm;Trusted_Connection=True",
                "Reports": "Host=reports;Database=bi;Username=ro;Password=pw",
              },
              "Logging": {}
            }
            """;
        var app = SqlDiscovery.FromAppSettings("appsettings.json", appsettings);
        Assert.Equal(2, app.Count);
        Assert.Equal(("Default", SqlEngine.SqlServer, "Crm"), (app[0].Connection.Name, app[0].Connection.Engine, app[0].Connection.Database));
        Assert.Equal(("Reports", SqlEngine.PostgreSql, "pw"), (app[1].Connection.Name, app[1].Connection.Engine, app[1].Password));

        var alembic = SqlDiscovery.FromAlembic("alembic.ini", "[alembic]\nscript_location = migrations\nsqlalchemy.url = postgresql://u:p@localhost/app\n");
        Assert.Equal(("app", "p"), (alembic.Single().Connection.Database, alembic.Single().Password));
        Assert.Empty(SqlDiscovery.FromAlembic("alembic.ini", "sqlalchemy.url = driver://user:pass@localhost/dbname"));

        const string django = """
            DATABASES = {
                'default': {
                    'ENGINE': 'django.db.backends.postgresql',
                    'NAME': 'site',
                    'USER': 'django',
                    'PASSWORD': os.environ['DB_PASSWORD'],
                    'HOST': 'localhost',
                    'PORT': 5434,
                }
            }
            """;
        var dj = SqlDiscovery.FromDjango("mysite/settings.py", django).Single();
        Assert.Equal((SqlEngine.PostgreSql, "site", "django", 5434), (dj.Connection.Engine, dj.Connection.Database, dj.Connection.User, dj.Connection.Port));
        Assert.Null(dj.Password); // read from the environment: not guessed

        var lite = SqlDiscovery.FromDjango("settings.py", "DATABASES = {\n 'default': {\n  'ENGINE': 'django.db.backends.sqlite3',\n  'NAME': BASE_DIR / 'db.sqlite3',\n }\n}\n").Single();
        Assert.Equal((SqlEngine.Sqlite, "db.sqlite3"), (lite.Connection.Engine, lite.Connection.Database));
    }

    [Fact]
    public void A_project_folder_is_searched_and_each_database_offered_once()
    {
        var repo = Path.Combine(Path.GetTempPath(), "crew-sql-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(Path.Combine(repo, "api"));
            Directory.CreateDirectory(Path.Combine(repo, "node_modules", "pkg"));
            File.WriteAllText(Path.Combine(repo, ".env"), "PG_PASSWORD=fromenv\nDATABASE_URL=postgres://shop@localhost:5433/shop_dev\n");
            File.WriteAllText(Path.Combine(repo, "docker-compose.yml"), "services:\n  db:\n    image: postgres\n    ports:\n      - 5433:5432\n    environment:\n      POSTGRES_USER: shop\n      POSTGRES_PASSWORD: ${PG_PASSWORD}\n      POSTGRES_DB: shop_dev\n");
            File.WriteAllText(Path.Combine(repo, "api", "appsettings.Development.json"), "{\"ConnectionStrings\":{\"Main\":\"Data Source=app.db\"}}");
            File.WriteAllText(Path.Combine(repo, "node_modules", "pkg", ".env"), "DATABASE_URL=postgres://x@y/z");

            var found = SqlDiscovery.Find(repo);

            Assert.Equal(2, found.Count);
            Assert.Equal(".env · DATABASE_URL", found[0].Source);
            Assert.Equal("fromenv", found[0].Password); // from the compose file, the same database
            Assert.Equal("api/appsettings.Development.json · Main", found[1].Source);
        }
        finally { Directory.Delete(repo, recursive: true); }
    }

    [Theory]
    // A password's "?", ";", "/" or "@" stays in the password, never in Host (Host is saved; a password never is).
    [InlineData("postgres://app:pa?ss@db.example.com/shop", "db.example.com", 0, "shop", "app", "pa?ss")]
    [InlineData("mssql://sa:p;ss@db/shop", "db", 0, "shop", "sa", "p;ss")]
    [InlineData("mysql://app:a/b@db:3307/blog", "db", 3307, "blog", "app", "a/b")]
    [InlineData("postgres://app:p@ss@db/shop", "db", 0, "shop", "app", "p@ss")]
    // An "@" in the options isn't the user's.
    [InlineData("postgres://app:pw@db/shop?application_name=me@laptop", "db", 0, "shop", "app", "pw")]
    [InlineData("jdbc:sqlserver://sql01:1444;databaseName=Sales;user=sa;password=a@b", "sql01", 1444, "Sales", "sa", "a@b")]
    public void A_URL_s_password_never_lands_in_its_host(string url, string host, int port, string database, string user, string password)
    {
        var (c, pw) = SqlUrls.Parse(url)!.Value;

        Assert.Equal((host, port, database, user, password), (c.Host, c.Port, c.Database, c.User, pw));
    }

    [Fact]
    public void A_connection_string_s_engine_from_its_name_then_port_then_keys()
    {
        // Host is Npgsql's key, but the setting says MySQL (and the port agrees).
        Assert.Equal(SqlEngine.MySql, SqlUrls.ParseConnectionString("Host=db;Port=3306;Database=shop;Uid=app;Pwd=x", "MySql")!.Value.Info.Engine);
        Assert.Equal(SqlEngine.MySql, SqlUrls.ParseConnectionString("Host=db;Port=3306;Database=shop;User=app")!.Value.Info.Engine);
        Assert.Equal(SqlEngine.SqlServer, SqlUrls.ParseConnectionString("Server=db;Database=shop;User Id=app", "SqlServer")!.Value.Info.Engine);
        Assert.Equal(SqlEngine.PostgreSql, SqlUrls.ParseConnectionString("Host=db;Database=shop;Username=app")!.Value.Info.Engine);
        // Quoted values as ADO.NET reads them.
        var quoted = SqlUrls.ParseConnectionString("Host=db;Database=shop;Username=app;Password=\"a;b=c\"")!.Value;
        Assert.Equal(("db", "shop", "a;b=c"), (quoted.Info.Host, quoted.Info.Database, quoted.Password));
    }

    [Fact]
    public void Django_reads_only_the_default_database_with_Windows_line_ends()
    {
        const string settings = "DATABASES = {\r\n    'default': {\r\n        'ENGINE': 'django.db.backends.postgresql',\r\n        'NAME': os.environ['DB_NAME'],\r\n"
            + "        'PASSWORD': os.environ['DB_PASSWORD'],\r\n        'HOST': 'db',\r\n    },\r\n    'replica': {\r\n        'ENGINE': 'django.db.backends.postgresql',\r\n"
            + "        'NAME': 'replica_db',\r\n        'PASSWORD': 'replicapw',\r\n        'HOST': 'replica-host',\r\n    }\r\n}\r\n\r\n"
            + "AUTH_PASSWORD_VALIDATORS = [\r\n    {'NAME': 'django.contrib.auth.password_validation.UserAttributeSimilarityValidator'},\r\n]\r\n";

        // default's NAME comes from the environment: nothing is guessed, and nothing is taken from the replica or the validators.
        Assert.Empty(SqlDiscovery.FromDjango("settings.py", settings));

        var named = SqlDiscovery.FromDjango("settings.py", settings.Replace("os.environ['DB_NAME']", "'site'")).Single();
        Assert.Equal(("site", "db", (string?)null), (named.Connection.Database, named.Connection.Host, named.Password));
    }

    [Fact]
    public void Compose_ports_with_a_variable_are_filled_before_they_re_split()
    {
        const string compose = "services:\n  db:\n    image: postgres:16\n    ports:\n      - \"${PGPORT:-5433}:5432\"\n";

        Assert.Equal(5433, SqlDiscovery.FromCompose("compose.yml", compose).Single().Connection.Port);
        Assert.Equal(6000, SqlDiscovery.FromCompose("compose.yml", compose, new Dictionary<string, string> { ["PGPORT"] = "6000" }).Single().Connection.Port);
    }

    [Fact]
    public void MySQL_dotenv_credentials_pair_a_user_with_its_own_password()
    {
        var app = SqlDiscovery.FromEnv(".env", "MYSQL_HOST=db\nMYSQL_USER=app\nMYSQL_ROOT_PASSWORD=rootpw\nMYSQL_DATABASE=blog").Single();
        Assert.Equal(("app", (string?)null), (app.Connection.User, app.Password)); // never app with root's password

        var root = SqlDiscovery.FromEnv(".env", "MYSQL_HOST=db\nMYSQL_PASSWORD=apppw\nMYSQL_ROOT_PASSWORD=rootpw\nMYSQL_DATABASE=blog").Single();
        Assert.Equal(("root", "rootpw"), (root.Connection.User, root.Password));

        var both = SqlDiscovery.FromEnv(".env", "MYSQL_HOST=db\nMYSQL_USER=app\nMYSQL_PASSWORD=apppw\nMYSQL_ROOT_PASSWORD=rootpw").Single();
        Assert.Equal(("app", "apppw"), (both.Connection.User, both.Password));
    }
}
