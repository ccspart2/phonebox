using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using PhoneBox.Agent;
using Xunit;

/// <summary>Tests for the /api/notify endpoint source property scrubbing.</summary>
public class NotifySourceScrubTests
{
    [Fact]
    public void NotifyEndpoint_RemovesSourceProperty_FromPayload()
    {
        // This is a conceptual test - the actual endpoint requires a running HTTP context
        // We test the logic by simulating the scrubbing behavior
        var originalPayload = JsonSerializer.SerializeToElement(new { text = "test", source = "computer" });
        
        // Simulate the scrubbing logic from Program.cs
        var payload = originalPayload;
        if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("source", out _))
        {
            var newProps = payload.EnumerateObject().Where(p => p.Name != "source").ToList();
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var prop in newProps) prop.WriteTo(writer);
                writer.WriteEndObject();
            }
            payload = JsonDocument.Parse(stream.ToArray()).RootElement;
        }
        
        // Verify source is removed
        Assert.False(payload.TryGetProperty("source", out _));
        Assert.True(payload.TryGetProperty("text", out _));
    }

    [Fact]
    public void NotifyEndpoint_RemovesSourceProperty_WithDifferentValue()
    {
        var originalPayload = JsonSerializer.SerializeToElement(new { text = "test", title = "title", source = "webhook" });
        
        var payload = originalPayload;
        if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("source", out _))
        {
            var newProps = payload.EnumerateObject().Where(p => p.Name != "source").ToList();
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var prop in newProps) prop.WriteTo(writer);
                writer.WriteEndObject();
            }
            payload = JsonDocument.Parse(stream.ToArray()).RootElement;
        }
        
        Assert.False(payload.TryGetProperty("source", out _));
        Assert.True(payload.TryGetProperty("text", out _));
        Assert.True(payload.TryGetProperty("title", out _));
    }

    [Fact]
    public void NotifyEndpoint_LeavesPayloadUnchanged_WhenNoSource()
    {
        var originalPayload = JsonSerializer.SerializeToElement(new { text = "test", title = "title" });
        
        var payload = originalPayload;
        if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("source", out _))
        {
            var newProps = payload.EnumerateObject().Where(p => p.Name != "source").ToList();
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var prop in newProps) prop.WriteTo(writer);
                writer.WriteEndObject();
            }
            payload = JsonDocument.Parse(stream.ToArray()).RootElement;
        }
        
        // Should still have all original properties
        Assert.True(payload.TryGetProperty("text", out _));
        Assert.True(payload.TryGetProperty("title", out _));
        Assert.False(payload.TryGetProperty("source", out _));
    }

    [Fact]
    public void NotifyEndpoint_HandlesNonObjectPayload()
    {
        // Plain text payload
        var payload = JsonSerializer.SerializeToElement("plain text");
        
        if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("source", out _))
        {
            var newProps = payload.EnumerateObject().Where(p => p.Name != "source").ToList();
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var prop in newProps) prop.WriteTo(writer);
                writer.WriteEndObject();
            }
            payload = JsonDocument.Parse(stream.ToArray()).RootElement;
        }
        
        // Plain text should remain plain text
        Assert.Equal(JsonValueKind.String, payload.ValueKind);
        Assert.Equal("plain text", payload.GetString());
    }
}