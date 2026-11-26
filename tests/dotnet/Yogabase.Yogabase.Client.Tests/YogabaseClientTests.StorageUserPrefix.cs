using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Yogabase.Yogabase;

namespace Yogabase.Tests;

// The storage rules the contract states since 2026-11-26: objects are the project's except under users/{sub}/, which
// only that signed-in user reaches, and an upload over the project's largest object is a named 413. The gateway
// decides all of them; this client sends the key as given and surfaces the refusal by its code.
public sealed partial class YogabaseClientTests
{
    private const string UserASubject = "0b6f3c1e-7a42-4d4e-9f1a-2c3b4d5e6f70";

    [Fact]
    public async Task AKeyUnderTheUsersOwnPrefixIsSentAsGivenWithItsCaseKept()
    {
        var bytes = Encoding.UTF8.GetBytes("{}");
        var key = $"users/{UserASubject}/save 1.json";
        string? path = null;
        var handler = new ScriptedHandler((request, _) =>
        {
            path = request.RequestUri!.AbsolutePath;
            return Task.FromResult(Json(HttpStatusCode.Created, JsonSerializer.Serialize(new
            {
                key,
                digest = "sha256:" + LowerHex(SHA256.HashData(bytes)),
                sizeBytes = bytes.Length,
                encryption = "AES256",
                alreadyExisted = false,
            })));
        });
        await using var client = Client(handler, await AuthenticatedStoreAsync());

        var written = await client.Storage.PutBytesAsync(key, bytes, "application/json", "request-1", TestContext.Current.CancellationToken);

        Assert.Equal(key, written.Key);
        Assert.Equal($"/v1/storage/objects/users/{UserASubject}/save%201.json", path);
    }

    [Theory]
    [InlineData(403, "key_outside_user_prefix", null)]
    [InlineData(403, "key_user_prefix_ambiguous", null)]
    [InlineData(413, "object_too_large", 33_554_432L)]
    public async Task AStorageRefusalOfTheUserPrefixOrTheSizeCarriesItsCode(int status, string code, long? limitBytes)
    {
        var problem = limitBytes is null
            ? $"{{\"title\":\"Refused\",\"status\":{status},\"detail\":\"Refused.\",\"code\":\"{code}\"}}"
            : $"{{\"title\":\"Refused\",\"status\":{status},\"detail\":\"Too large.\",\"code\":\"{code}\",\"limitBytes\":{limitBytes}}}";
        var handler = new ScriptedHandler((_, _) => Task.FromResult(Json((HttpStatusCode)status, problem)));
        await using var client = Client(handler, await AuthenticatedStoreAsync());

        var put = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Storage.PutBytesAsync(
            "users/another-user/save.json", [1], "application/json", "request-1", TestContext.Current.CancellationToken));
        Assert.Equal((status, code, limitBytes), (put.StatusCode, put.Code, put.LimitBytes));

        if (status == 403)
        {
            var get = await Assert.ThrowsAsync<YogabaseApiException>(() => client.Storage.GetAsync(
                "Users/save.json", TestContext.Current.CancellationToken));
            Assert.Equal((status, code), (get.StatusCode, get.Code));
        }
    }
}
