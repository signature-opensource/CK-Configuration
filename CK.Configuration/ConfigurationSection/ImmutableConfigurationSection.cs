using CK.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace CK.Core;


/// <summary>
/// Immutable capture of a <see cref="IConfigurationSection"/>.
/// </summary>
/// <remarks>
/// If persistence of configuration must be implemented once, the potential parent configurations MUST NOT be flattened
/// (even the parent for a child): configurations may be combined by consumer in a complex way, the whole parent chain
/// must be restored to guaranty the same "final configuration".
/// If you doubt consider this question: how do you know if a given property is "additive" - because it belongs to
/// a set - or is "overridable"/"replacable"?
/// </remarks>
public sealed class ImmutableConfigurationSection : IConfigurationSection
{
    readonly string _key;
    readonly string _path;
    readonly string? _value;
    readonly ImmutableConfigurationSection[] _children;
    readonly ImmutableConfigurationSection? _lookupParent;

    /// <summary>
    /// Initializes a new <see cref="ImmutableConfigurationSection"/>.
    /// <para>
    /// The <paramref name="lookupParent"/> is used only for <see cref="TryLookupSection(string)"/> and <see cref="TryLookupValue(string)"/>.
    /// It is not exposed and this is intended since it will introduce an inconsistency: this "child" cannot appear in the
    /// parent children (<see cref="ImmutableConfigurationSection.GetChildren()"/>). The new section can even "hide" an existing section of the
    /// parent. Think to it as a convenient fallback mechanism that makes sense from the child section only even if <see cref="LookupAllSection"/>
    /// enables a more complex analysis through the parents: parent sections can be combined in a complex way if needed.
    /// </para>
    /// </summary>
    /// <param name="section">The section to capture.</param>
    /// <param name="lookupParent">
    /// Optional parent of the <paramref name="section"/>. The parent path must match the parent of the
    /// section path otherwise an <see cref="ArgumentException"/> is raised.
    /// <para>
    /// Without it, a section whose path has several segments is detached: it gets one empty ancestor per level of its
    /// path (the same rule as a missing section of <see cref="GetSection(string)"/>), so its chain is complete and
    /// nothing is found above it. When the sections above matter (their "Defaults"), give the lookup parent, or obtain
    /// the section with the <see cref="GetSection(string)"/> of its parent.
    /// </para>
    /// </param>
    public ImmutableConfigurationSection( IConfigurationSection section, ImmutableConfigurationSection? lookupParent = null )
    {
        Debug.Assert( ConfigurationPath.KeyDelimiter == ":" );
        if( lookupParent != null )
        {
            if( !section.GetParentPath().Equals( lookupParent.Path, StringComparison.OrdinalIgnoreCase ) )
            {
                Throw.ArgumentException( nameof( lookupParent ), $"Expected section path to be '{lookupParent.Path}:{section.Key}', got '{section.Path}'." );
            }
        }
        else
        {
            lookupParent = CreateEmptyAncestors( section.Path );
        }
        _lookupParent = lookupParent;
        _key = section.Key;
        _path = section.Path;
        _value = section.Value;
        _children = section.GetChildren().Select( c => new ImmutableConfigurationSection( this, c ) ).ToArray();
    }

    // No check for parent.
    ImmutableConfigurationSection( ImmutableConfigurationSection parent, IConfigurationSection section )
    {
        _lookupParent = parent;
        _key = section.Key;
        _path = section.Path;
        _value = section.Value;
        _children = section.GetChildren().Select( c => new ImmutableConfigurationSection( this, c ) ).ToArray();
    }

    // The empty ancestors of a detached section: one per level of its parent path, null for a root.
    static ImmutableConfigurationSection? CreateEmptyAncestors( string path )
    {
        var parentPath = ConfigurationPath.GetParentPath( path );
        if( parentPath == null ) return null;
        ImmutableConfigurationSection? current = null;
        int start = 0;
        for(; ; )
        {
            int idx = parentPath.IndexOf( ':', start );
            var end = idx < 0 ? parentPath.Length : idx;
            current = new ImmutableConfigurationSection( current, parentPath.Substring( 0, end ), parentPath.Substring( start, end - start ) );
            if( idx < 0 ) return current;
            start = idx + 1;
        }
    }

    // Unexisting section.
    ImmutableConfigurationSection( ImmutableConfigurationSection? parent, string path, string key )
    {
        _key = key;
        _path = path;
        _children = Array.Empty<ImmutableConfigurationSection>();
        _lookupParent = parent;
    }

    /// <summary>
    /// Gets a configuration value. Setting it throws a <see cref="NotSupportedException"/>. 
    /// </summary>
    /// <param name="path">The configuration key or a path to a subordinated key.</param>
    /// <returns>The value or null if not found.</returns>
    public string? this[string path]
    {
        get
        {
            var sKey = path.AsSpan();
            return Find( ref sKey, _children )?.Value;
        }
        set => Throw.NotSupportedException( $"This configuration '{_path}' is locked." );
    }

    /// <inheritdoc />
    public string Key => _key;

    /// <inheritdoc />
    public string Path => _path;

    /// <summary>
    /// Gets the section value. Setting it throws a <see cref="NotSupportedException"/>. 
    /// </summary>
    public string? Value
    {
        get => _value;
        set => Throw.NotSupportedException( $"This configuration '{_path}' is locked." );
    }

    /// <summary>
    /// Gets whether this configuration has children.
    /// </summary>
    public bool HasChildren => _children.Length > 0;

    IEnumerable<IConfigurationSection> IConfiguration.GetChildren() => _children;

    /// <summary>
    /// Gets the immediate descendant configuration sub-sections: they are also <see cref="ImmutableConfigurationSection"/>.
    /// </summary>
    /// <returns>The configuration sub-sections.</returns>
    public IReadOnlyList<ImmutableConfigurationSection> GetChildren() => _children;

    IConfigurationSection IConfiguration.GetSection( string path ) => GetSection( path );

    /// <summary>
    /// The standard <see cref="IConfiguration.GetSection(string)"/> creates a non existing section
    /// instance. This one simply return null if the section cannot be found.
    /// </summary>
    /// <param name="path">The configuration key or a path to a subordinated key.</param>
    /// <returns>The section or null.</returns>
    public ImmutableConfigurationSection? TryGetSection( string path )
    {
        var sKey = path.AsSpan();
        return Find( ref sKey, _children );
    }

    /// <summary>
    /// Gets a subordinated section by its key (or path) or throws an <see cref="InvalidOperationException"/> if not found.
    /// <para>
    /// This is primarily defined to hide the GetRequiredSection extension method on IConfigurationSection. In practice,
    /// we avoid any exception while analyzing configuration: the
    /// <see cref="ConfigurationSectionExtension.GetRequiredSection(ImmutableConfigurationSection, IActivityMonitor, string)">GetRequiredSection(IActivityMonitor, string)</see>
    /// extension method (that emits an error and returns null) should always be used.
    /// </para>
    /// </summary>
    /// <param name="path">The configuration key or a path to a subordinated key.</param>
    /// <returns></returns>
    public ImmutableConfigurationSection GetRequiredSection( string path )
    {
        MutableConfigurationSection.CheckPathArgument( path );
        var c = TryGetSection( path );
        if( c == null )
        {
            Throw.InvalidOperationException( $"Configuration path '{path}' not found in '{Path}'." );
        }
        return c;
    }

    /// <summary>
    /// Tries to find a value in this section or in the parent section.
    /// If a section with the key is found above but has no value (because it has children),
    /// this returns null. Use <see cref="TryLookupSection(string)"/> to lookup for a section.
    /// </summary>
    /// <param name="path">The configuration key or a path to a subordinated key.</param>
    /// <returns>The non null value if found.</returns>
    [Obsolete( "The implicit scope inheritance is deprecated: use the TryResolveValue extension method (this section, then the \"Defaults\" sections above)." )]
    public string? TryLookupValue( string path ) => TryLookupSection( path )?.Value;

    /// <summary>
    /// Tries to find a value in this section or in the parent section.
    /// If a section with the key is found above but has no value (because it has children),
    /// this returns null. Use <see cref="TryLookupSection(string)"/> to lookup for a section.
    /// </summary>
    /// <param name="path">The configuration key or a path to a subordinated key.</param>
    /// <param name="distance">Outputs the distance from this section to the section that carries the entry.</param>
    /// <returns>The non null value if found.</returns>
    [Obsolete( "The implicit scope inheritance is deprecated: use the TryResolveValue extension method (this section, then the \"Defaults\" sections above)." )]
    public string? TryLookupValue( string path, out int distance ) => TryLookupSection( path, out distance )?.Value;

    /// <summary>
    /// Tries to find a section in this section or in a parent section.
    /// </summary>
    /// <param name="path">The configuration key or a path to a subordinated key.</param>
    /// <returns>The non null section if found.</returns>
    [Obsolete( "The implicit scope inheritance is deprecated: use the TryResolveSection extension method (this section, then the \"Defaults\" sections above)." )]
    public ImmutableConfigurationSection? TryLookupSection( string path ) => TryLookupSection( path, out var _ );

    /// <summary>
    /// Tries to find a section in this section or in a parent section.
    /// </summary>
    /// <param name="path">The configuration key or a path to a subordinated key.</param>
    /// <param name="distance">Outputs the distance from this section to the returned section.</param>
    /// <returns>The non null section if found.</returns>
    [Obsolete( "The implicit scope inheritance is deprecated: use the TryResolveSection extension method (this section, then the \"Defaults\" sections above)." )]
    public ImmutableConfigurationSection? TryLookupSection( string path, out int distance )
    {
        MutableConfigurationSection.CheckPathArgument( path );
        ImmutableConfigurationSection? result;
        distance = 0;
        var s = this;
        do
        {
            if( (result = s.TryGetSection( path )) != null ) break;
            ++distance;
        }
        while( (s = s._lookupParent) != null );
        return result;
    }

    /// <summary>
    /// Enumerates all child sections from root configuration up to the child of this section.
    /// <para>
    /// Sections that appear in the path from the root to this one are skipped by this function by default.
    /// </para>
    /// </summary>
    /// <param name="path">The configuration key or a path to a subordinated key.</param>
    /// <param name="skipSectionsOnThisPath">
    /// Set it to false to return sections that occur on this path.
    /// This is generally not what you want.
    /// </param>
    /// <returns>All the sections above and the child section if any.</returns>
    public IEnumerable<ImmutableConfigurationSection> LookupAllSection( string path, bool skipSectionsOnThisPath = true ) => DoLookupAllSection( path, skipSectionsOnThisPath ? this : null );

    IEnumerable<ImmutableConfigurationSection> DoLookupAllSection( string path, ImmutableConfigurationSection? caller )
    {
        if( _lookupParent != null )
        {
            foreach( var s in _lookupParent.DoLookupAllSection( path, caller != null ? this : null ) )
            {
                yield return s;
            }
        }
        var sKey = path.AsSpan();
        var sub = Find( ref sKey, _children, skip: caller );
        if( sub != null ) yield return sub;
    }

    /// <summary>
    /// Enumerates all child sections from root configuration up to the direct child of this section with the
    /// relative distance from this section to the found ones. If a direct child section exists it is the last
    /// enumerated value at a 0 distance.
    /// <para>
    /// Sections that appear in the path from the root to this one are skipped by this function by default.
    /// </para>
    /// </summary>
    /// <param name="path">The configuration key or a path to a subordinated key.</param>
    /// <param name="skipSectionsOnThisPath">
    /// Set it to false to return sections that occur on this path.
    /// This is generally not what you want.
    /// </param>
    /// <returns>All the sections above and the direct child section (at 0 distance) if any.</returns>
    public IEnumerable<(ImmutableConfigurationSection, int)> LookupAllSectionWithDistance( string path, bool skipSectionsOnThisPath = true )
    {
        return DoLookupAllSectionWithDistance( path, skipSectionsOnThisPath ? this : null, 0 );
    }

    IEnumerable<(ImmutableConfigurationSection, int)> DoLookupAllSectionWithDistance( string path, ImmutableConfigurationSection? caller, int distance )
    {
        if( _lookupParent != null )
        {
            foreach( var s in _lookupParent.DoLookupAllSectionWithDistance( path, caller != null ? this : null, distance + 1 ) )
            {
                yield return s;
            }
        }
        var sKey = path.AsSpan();
        var sub = Find( ref sKey, _children, skip: caller );
        if( sub != null ) yield return (sub, distance);
    }

    /// <summary>
    /// Gets a possibly empty sub section (<see cref="ConfigurationExtensions.Exists(IConfigurationSection)"/> is false).
    /// </summary>
    /// <param name="path">The configuration key or a path to a subordinated key.</param>
    /// <remarks>
    /// This returns an empty section. To avoid totally useless allocations,
    /// use <see cref="TryGetSection(string)"/> to have a null section if it doesn't exist.
    /// <para>
    /// A missing section has one empty section per missing level of the <paramref name="path"/> between it and the
    /// deepest existing one: its lookup parent is its real parent (the <see cref="LookupAllSection"/> and the
    /// "Defaults" of each level above are reachable from it), its <see cref="Key"/> is the last segment of its path.
    /// </para>
    /// </remarks>
    public ImmutableConfigurationSection GetSection( string path )
    {
        var sKey = path.AsSpan();
        var current = this;
        for(; ; )
        {
            var idx = sKey.IndexOf( ':' );
            var segment = idx < 0 ? sKey : sKey.Slice( 0, idx );
            var sub = FindChild( segment, current._children, null );
            if( sub == null )
            {
                // One empty section per missing level.
                for(; ; )
                {
                    var key = segment.ToString();
                    current = new ImmutableConfigurationSection( current, current._path.Length == 0 ? key : $"{current._path}:{key}", key );
                    if( idx < 0 ) return current;
                    sKey = sKey.Slice( idx + 1 );
                    idx = sKey.IndexOf( ':' );
                    segment = idx < 0 ? sKey : sKey.Slice( 0, idx );
                }
            }
            current = sub;
            if( idx < 0 ) return current;
            sKey = sKey.Slice( idx + 1 );
        }
    }

    static ImmutableConfigurationSection? Find( ref ReadOnlySpan<char> sKey, ImmutableConfigurationSection[] children, ImmutableConfigurationSection? skip = null )
    {
        for(; ; )
        {
            var idx = sKey.IndexOf( ':' );
            if( idx < 0 ) return FindChild( sKey, children, skip );
            var sub = FindChild( sKey.Slice( 0, idx ), children, skip );
            sKey = sKey.Slice( idx + 1 );
            if( sub == null ) return null;
            children = sub._children;
        }
    }

    static ImmutableConfigurationSection? FindChild( ReadOnlySpan<char> sKey, ImmutableConfigurationSection[] children, ImmutableConfigurationSection? skip )
    {
        foreach( var child in children )
        {
            if( child != skip && sKey.Equals( child.Key, StringComparison.OrdinalIgnoreCase ) ) return child;
        }
        return null;
    }

    /// <summary>
    /// Returns the never changing <see cref="Util.NoChangeToken"/>.
    /// </summary>
    /// <returns>A never changing token.</returns>
    public IChangeToken GetReloadToken() => Util.NoChangeToken;

    /// <summary>
    /// Creates a ImmutableConfigurationSection from a JSON (comments are ignored).
    /// </summary>
    /// <param name="path">The section path. It must be <see cref="MutableConfigurationSection.IsValidPath(ReadOnlySpan{char})"/>.</param>
    /// <param name="json">the JSON configuration.</param>
    /// <param name="checkPropertyNameUnicity">Optionally allow duplicate property names to appear: last occurrence wins.</param>
    /// <returns>A new root section.</returns>
    public static ImmutableConfigurationSection CreateFromJson( string path, string json, bool checkPropertyNameUnicity = true )
    {
        var c = new MutableConfigurationSection( path ).AddJson( json, checkPropertyNameUnicity );
        return new ImmutableConfigurationSection( c );
    }

    /// <summary>
    /// Creates a ImmutableConfigurationSection from a JSON (comments are ignored).
    /// </summary>
    /// <param name="parentPath">The parent section path. It must be null or empty or <see cref="MutableConfigurationSection.IsValidPath(ReadOnlySpan{char})"/>.</param>
    /// <param name="json">the JSON configuration.</param>
    /// <param name="key">The key name. It must be <see cref="MutableConfigurationSection.IsValidKey(ReadOnlySpan{char})"/>.</param>
    /// <param name="checkPropertyNameUnicity">Optionally allow duplicate property names to appear: last occurrence wins.</param>
    /// <returns>A new root section.</returns>
    public static ImmutableConfigurationSection CreateFromJson( string? parentPath, string key, string json, bool checkPropertyNameUnicity = true )
    {
        var c = new MutableConfigurationSection( parentPath, key ).AddJson( json, checkPropertyNameUnicity );
        return new ImmutableConfigurationSection( c );
    }

    /// <summary>
    /// Overridden to display the path and the value or the count of children.
    /// </summary>
    /// <returns>A readable string.</returns>
    public override string ToString() => $"{_path} = {(_value ?? (_children.Length != 0 ? $"{_children.Length} children" : "!Exists"))}";
}
