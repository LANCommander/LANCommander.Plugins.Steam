using System;
using System.Collections.Generic;
using System.Text;

namespace LANCommander.Steam.Services;

/// <summary>
/// A block of Valve's KeyValues text, as SteamCMD prints app and package info: quoted keys, each
/// followed by a quoted value or a braced block.
/// </summary>
internal sealed class VdfNode
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, VdfNode> _children = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The block's keys in the order they appear, values and blocks alike.</summary>
    public List<string> Keys { get; } = [];

    public string? Value(string key) => _values.GetValueOrDefault(key);

    public VdfNode? Child(string key) => _children.GetValueOrDefault(key);

    /// <summary>The nested blocks, in order.</summary>
    public IEnumerable<(string Key, VdfNode Node)> Children()
    {
        foreach (var key in Keys)
            if (_children.TryGetValue(key, out var child))
                yield return (key, child);
    }

    /// <summary>The plain values, in order.</summary>
    public IEnumerable<(string Key, string Value)> Values()
    {
        foreach (var key in Keys)
            if (_values.TryGetValue(key, out var value))
                yield return (key, value);
    }

    /// <summary>A value some blocks down, e.g. <c>Path("common", "name")</c>.</summary>
    public string? Path(params string[] keys)
    {
        var node = this;

        for (var i = 0; i < keys.Length - 1; i++)
        {
            node = node.Child(keys[i]);

            if (node is null)
                return null;
        }

        return node.Value(keys[^1]);
    }

    // The first of a repeated key wins, as Steam's own reader does
    internal void Add(string key, string value)
    {
        if (!_values.ContainsKey(key) && !_children.ContainsKey(key))
        {
            _values[key] = value;
            Keys.Add(key);
        }
    }

    internal void Add(string key, VdfNode child)
    {
        if (!_values.ContainsKey(key) && !_children.ContainsKey(key))
        {
            _children[key] = child;
            Keys.Add(key);
        }
    }
}

internal static class Vdf
{
    /// <summary>
    /// Reads the first <c>"key" { ... }</c> block in <paramref name="text"/>, skipping anything before
    /// it. Returns null when there is none.
    /// </summary>
    public static (string Key, VdfNode Node)? ParseBlock(string text)
    {
        var position = 0;

        while (true)
        {
            var key = Next(text, ref position);

            if (key is null)
                return null;

            if (key.Value.Kind != TokenKind.String)
                continue;

            var save = position;
            var next = Next(text, ref position);

            if (next is { Kind: TokenKind.Open })
                return (key.Value.Text, ReadBody(text, ref position));

            position = save;
        }
    }

    private static VdfNode ReadBody(string text, ref int position)
    {
        var node = new VdfNode();

        while (Next(text, ref position) is { } token)
        {
            if (token.Kind == TokenKind.Close)
                break;

            if (token.Kind != TokenKind.String)
                continue;

            var value = Next(text, ref position);

            if (value is null)
                break;

            if (value.Value.Kind == TokenKind.Open)
                node.Add(token.Text, ReadBody(text, ref position));
            else if (value.Value.Kind == TokenKind.String)
                node.Add(token.Text, value.Value.Text);
            else
                break;
        }

        return node;
    }

    private enum TokenKind { String, Open, Close }

    private readonly record struct Token(TokenKind Kind, string Text);

    private static Token? Next(string text, ref int position)
    {
        while (position < text.Length)
        {
            var c = text[position];

            if (c == '{')
            {
                position++;
                return new Token(TokenKind.Open, "{");
            }

            if (c == '}')
            {
                position++;
                return new Token(TokenKind.Close, "}");
            }

            if (c == '"')
            {
                position++;

                var value = new StringBuilder();

                while (position < text.Length && text[position] != '"')
                {
                    if (text[position] == '\\' && position + 1 < text.Length)
                    {
                        position++;

                        value.Append(text[position] switch
                        {
                            'n' => '\n',
                            't' => '\t',
                            var other => other,
                        });
                    }
                    else
                    {
                        value.Append(text[position]);
                    }

                    position++;
                }

                position++;

                return new Token(TokenKind.String, value.ToString());
            }

            position++;
        }

        return null;
    }
}
