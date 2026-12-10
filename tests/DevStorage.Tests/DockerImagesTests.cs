using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class DockerImagesTests
{
    private const string Images =
        """
        {"Containers":"N/A","CreatedAt":"2026-08-01 09:00:00 +0200 CEST","CreatedSince":"2 months ago","Digest":"<none>","ID":"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","Repository":"postgres","SharedSize":"N/A","Size":"438MB","Tag":"16","UniqueSize":"N/A","VirtualSize":"438MB"}
        {"Containers":"N/A","CreatedAt":"2026-05-01 09:00:00 +0200 CEST","CreatedSince":"5 months ago","Digest":"<none>","ID":"sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","Repository":"node","SharedSize":"N/A","Size":"1.1GB","Tag":"18","UniqueSize":"N/A","VirtualSize":"1.1GB"}
        {"Containers":"N/A","CreatedAt":"2026-09-20 09:00:00 +0200 CEST","CreatedSince":"3 weeks ago","Digest":"<none>","ID":"sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc","Repository":"redis","SharedSize":"N/A","Size":"117MB","Tag":"latest","UniqueSize":"N/A","VirtualSize":"117MB"}
        """;

    private const string Containers =
        """
        {"Command":"\"docker-entrypoint.s…\"","CreatedAt":"2026-10-01 12:00:00 +0200 CEST","ID":"1111","Image":"postgres:16","Names":"db","State":"exited","Status":"Exited (0) 8 days ago"}
        {"Command":"\"docker-entrypoint.s…\"","CreatedAt":"2026-10-08 12:00:00 +0200 CEST","ID":"2222","Image":"redis","Names":"cache","State":"running","Status":"Up 1 day"}
        """;

    [Fact]
    public void Images_no_container_was_made_from_are_unused_and_listed_first()
    {
        var list = DockerImages.Combine(Images, Containers);

        var node = list[0];
        Assert.Equal("node:18", node.Name);
        Assert.True(node.Unused);
        Assert.Equal(1_100_000_000, node.Bytes);
        Assert.Equal("docker image rm node:18", node.RemoveCommand);

        var postgres = list.Single(i => i.Name == "postgres:16");
        Assert.False(postgres.Unused);
        Assert.False(postgres.Running);
        Assert.Equal(new DateTime(2026, 10, 1, 10, 0, 0, DateTimeKind.Utc), postgres.LastUsedUtc);

        var redis = list.Single(i => i.Name == "redis:latest");
        Assert.True(redis.Running);
    }

    [Fact]
    public void Nothing_from_docker_means_nothing_listed() => Assert.Empty(DockerImages.Combine("", ""));
}
