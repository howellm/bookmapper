using BookMapper.Api.Data;
using Npgsql;

namespace BookMapper.Api.Tests;

public class ConnectionStringTests
{
    [Fact]
    public void Converts_a_Neon_style_url()
    {
        var result = new NpgsqlConnectionStringBuilder(ConnectionStrings.Normalize(
            "postgresql://app_owner:p%40ss%3Aword@ep-cool-name-123.us-east-2.aws.neon.tech/bookmapper?sslmode=require&channel_binding=require"));

        Assert.Equal("ep-cool-name-123.us-east-2.aws.neon.tech", result.Host);
        Assert.Equal(5432, result.Port);
        Assert.Equal("bookmapper", result.Database);
        Assert.Equal("app_owner", result.Username);
        Assert.Equal("p@ss:word", result.Password);
        Assert.Equal(SslMode.Require, result.SslMode);
    }

    [Fact]
    public void Keeps_an_explicit_port_and_extra_options()
    {
        var result = new NpgsqlConnectionStringBuilder(ConnectionStrings.Normalize(
            "postgres://u:p@db.example.com:6543/app?sslmode=verify-full&timeout=30"));

        Assert.Equal(6543, result.Port);
        Assert.Equal(SslMode.VerifyFull, result.SslMode);
        Assert.Equal(30, result.Timeout);
    }

    [Fact]
    public void Leaves_keyword_strings_alone()
    {
        const string value = "Host=localhost;Database=bookmapper";
        Assert.Equal(value, ConnectionStrings.Normalize(value));
        Assert.Equal("", ConnectionStrings.Normalize(null));
    }
}
