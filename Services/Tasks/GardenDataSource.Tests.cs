using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Tasks;

public class GardenDataSourceTests
{
    private sealed class ProfileEndpoint(string body) : HttpMessageHandler
    {
        public string? Path;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Path = request.RequestUri?.AbsolutePath;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }

    [TestCase("{\"experience\":520.5}", 520.5)]
    [TestCase("{\"experience\":0}", 0d)]
    [TestCase("{}", null)]
    [TestCase("{\"experience\":-1}", null)]
    public async Task ReadsExperienceFromTheRequestedProfile(string body, double? xp)
    {
        var endpoint = new ProfileEndpoint(body);
        using var http = new HttpClient(endpoint) { BaseAddress = new Uri("http://profile.test") };
        var source = new ProfileGardenDataSource(ProfileGardenDataSource.CreateClient(http));
        (await source.GetExperience("player", "profile")).Should().Be(xp);
        endpoint.Path.Should().Be("/api/profile/player/profile/data/garden");
    }
}
