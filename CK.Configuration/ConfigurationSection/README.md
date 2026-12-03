# Mutable & ImmutableConfigurationSection

These 2 helpers implement [IConfigurationSection](https://learn.microsoft.com/dotnet/api/microsoft.extensions.configuration.iconfigurationsection).

The [MutableConfigurationSection](MutableConfigurationSection.cs) can be changed and JSON configuration can easily
be merged. It acts as a builder for immutable configuration.

[ImmutableConfigurationSection](ImmutableConfigurationSection.cs) captures once for all the content and path of any
other `IConfigurationSection`.

## The path/key ambiguity.
We use `path` instead of `key` parameter name to remind you that a relative path
is always available in the configuration API (like the helpers described below) to address sub sections.

When `key` is used, it is only a key (no ':' separator in it) like in
`static bool MutableConfigurationSection.IsValidKey( ReadOnlySpan<char> sKey )`.

## The non existing section issue and the "default configuration".
A configuration section may not `Exists()`: it has no value nor children.
This is weird but this is how it has been designed. We respect this behavior:
`ImmutableConfigurationSection` captures such "non existing" sections.

The `Optional` below doesn't `Exists()`:
```jsonc
{
  // We want the Options with its default values...
  "Optional": {}
}
```
Moreover, any lookup to a sub section (`c.GetSection( "Optional" )`) creates a non existing section:
relying on `Exists()` to safely detect an "optional" section requires a more explicit approach.

We must have a way to say "I want to activate this Options with its default configuration".

We recommend to apply the following pattern:
- Allow the section to support a "true" or "false" boolean value (when it has no children).
- Opt-out: when a section must exist "by default" (of course with a sensible default configuration):
  - When the section has children, consider them as the configuration.
  - a "false" value skips the section.
  - a "true" or a non existing section applies the defaults.
- Opt-in: when a section must not exist "by default" (but still has a sensible default configuration):
  - When the section has children, consider them as the configuration.
  - a "false" value or a non existing section skips the section.
  - a "true" value applies the defaults.

The `ShouldApplyConfiguration` extension methods (in [ConfigurationSectionExtension](ConfigurationSectionExtension.cs))
implement this once for all.

## Reading a ImmutableConfigurationSection.

Configurations come from the "external world". They are like "user input" and one should never
throw when a user input is invalid: errors must be handled because an invalid user input is
everything but exceptional.

We use the `IActivityMonitor` to "catch" errors and we always try to process a configuration
as much as possible, signaling the errors and the warnings but not stopping on the first error.

At the root of a read, a typical pattern is:

```csharp
object? ReadSomeComplexStuff( IActivityMonitor monitor,
                              ImmutableConfigurationSection configuration )
{
    object? o;
    bool success = true;
    using( monitor.OnError( () => success = false ) )
    {
        o = DoRead( monitor, configuration );
    }
    return success ? o : null;
}
```
This is obviously more complex than throwing exceptions (and _alea jacta est_) but this is
how we do.

### The good parts.
The basic `ImmutableConfigurationSection` methods are:
- The `IConfigurationSection` inherited methods:
  - `string? Value { get; }` and `string? this[string path] { get; }` (setters throw
    a NotSupportedException).
  - `IReadOnlyList<ImmutableConfigurationSection> GetChildren()`
  - `IConfigurationSection IConfiguration.GetSection( string path )` is explicitly implemented and hidden by
    `ImmutableConfigurationSection GetSection( string path )`.

    Its contract is to return an empty (useless) section when the section doesn't exist. It is always better to use
    `ImmutableConfigurationSection? TryGetSection( string path )` that avoids a stupid allocation.
    A missing section keeps its chain: one empty section per missing level of the path, so its lookup parent is its
    real parent (the sections and the "Defaults" above stay reachable) and its `Key` is the last segment of its path.

  - The `ImmutableConfigurationSection? GetRequiredSection( IActivityMonitor monitor, string path )` extension method
    should be used instead of the `GetRequiredSection( string )` that throws an
    InvalidOperationException.
  
- The enumeration of the sections "above": `LookupAllSection( string path, bool skipSectionsOnThisPath = true )` and
  `LookupAllSectionWithDistance( ... )` enumerate the `path` child of each ancestor (following the lookup parents),
  from the root down, and finally this section's own child.

### The "Defaults" sections.

A configuration value is never implicitly inherited from the sections above: default values are explicit, in
`"Defaults"` sections (`ConfigurationSectionExtension.DefaultsKey`) that can appear at any level and apply to the
sections below them:

```jsonc
{
  "Defaults": { "Timeout": "00:00:10" },
  "Group": {
    "Defaults": { "Timeout": "00:00:20" },
    "A": { },                       // Timeout: 00:00:20 (the nearest "Defaults").
    "B": { "Timeout": "00:00:01" }  // Timeout: 00:00:01 (its own key).
  }
}
```

The extension methods resolve a path: the section's own key, otherwise the `"Defaults"` section of the nearest
ancestor that has it. The keys of the ancestors themselves are never used. A section's own `"Defaults"` is for the
sections below it, and a section inside a `"Defaults"` doesn't use this `"Defaults"`.
  - `ImmutableConfigurationSection? TryResolveSection( string path )` (and with an `out int distance`: 0 for the own key,
    otherwise the distance to the ancestor whose `"Defaults"` has it);
  - `string? TryResolveValue( string path )` (and with an `out int distance`);
  - `ResolveAllSection( string path )` and `ResolveAllSectionWithDistance( string path )`: the `path` of the
    `"Defaults"` above, from the root down, then the own key: for the values that combine instead of replacing each
    other (like the assemblies).

The `TryLookupValue` and `TryLookupSection` methods (and the typed `TryLookupXxxValue` / `LookupXxxValue` extensions)
look up the keys of the ancestors themselves (an implicit scope inheritance): they are obsolete.

### The bad parts.

Based on the previous "good" methods, extension methods have been defined:

- Parse, warn, with or without a default value for `boolean`, `int`, `TimeSpan`,
  `DateTime`, `Double` and `Enum`.

  Current helpers are not good enough. Below are the double helpers.
    - `double? TryGetDoubleValue( IActivityMonitor monitor, string path, double min = 0.0, double max = double.MaxValue )`
    - `double? TryResolveDoubleValue( IActivityMonitor monitor, string path, double min = 0.0, double max = double.MaxValue )` 
    - `double ResolveDoubleValue( IActivityMonitor monitor, string path, double defaultValue = 0.0 )`

    There are too many variations to capture: exist or not, parsable or not, in range (or other constraint) or
    not, whether a warning or an error should be emitted, etc.

    > This requires more thoughts. A less naïve, more explicit and versatile API should be invented
      here!

## Why is there no `IConfigurationSection.ToImmutableConfigurationSection()` extension method?
Short answer: because of the immutable section's lookup parent.

Long answer is that even if this extension method seems obvious, it is not.

When an `ImmutableConfigurationSection` is created it can be provided with a "lookup parent". This hidden parent
section supports `TryLookupXXX` methods that support an important feature: hierarchical configurations.

Hierarchical configurations is a way to keep a configuration [DRY](https://en.wikipedia.org/wiki/Don%27t_repeat_yourself) and understandable.
Since immutable configurations are immutable, this "parent" is not a true parent, the parent has no knowledge of
any child that use them as a "lookup parent": that's the reason why the lookup parent is not exposed on an immutable
configuration, only accessible by the `TryLookup` methods.

Obtaining an immutable from a `IConfigurationSection` (that can be of any type) is done by the constructor
(`lookupParent` is null by default):
```csharp
var c = new ImmutableConfigurationSection( section, lookupParent: null );
```
Without a lookup parent, a section whose path has several segments (`"A:B:C"`) is detached: it gets one empty ancestor
per level of its path, so its chain is complete and nothing is found above it. When the sections above matter (their
"Defaults"), give the lookup parent or obtain the section with the `GetSection` of its parent.

Let the proposed extension method be:
```csharp
/// <summary>
/// Ensures that the <see cref="IConfigurationSection"/> is a <see cref="ImmutableConfigurationSection"/>
/// or creates an <see cref="ImmutableConfigurationSection"/> from this section.
/// </summary>
/// <param name="section">This section.</param>
/// <param name="lookupParent">Optional lookup parent.</param>
/// <returns>This or a immutable section.</returns>
public static ImmutableConfigurationSection ToImmutableConfigurationSection( this IConfigurationSection section,
                                                                             ImmutableConfigurationSection? lookupParent = null )
{
    if( section is not ImmutableConfigurationSection r )
    {
        r = new ImmutableConfigurationSection( section, lookupParent );
    }
    return r;
}
```
This is obviously broken: as soon as the section is an immutable, the lookup parent will be what it was. This is
clearly not what we want. Is the following implementation better?
```csharp
public static ImmutableConfigurationSection ToImmutableConfigurationSection( this IConfigurationSection section,
                                                                             ImmutableConfigurationSection? lookupParent = null )
{
    if( section is not ImmutableConfigurationSection r )
    {
        return new ImmutableConfigurationSection( section, lookupParent );
    }
    if( r._lookupParent == lookupParent )
    {
        return r;
    }
    return new ImmutableConfigurationSection( section, lookupParent );
}
```
At least, it works without surprises. But the parameter is no more a "Optional lookup parent.", it's more
"Expected or lookup parent to consider", so what's the gain over the constructor?

_In fine_, this would be exactly like exposing a mutator 
`ImmutableConfigurationSection WithLookupParent( ImmutableConfigurationSection? lookupParent )` on the `ImmutableConfigurationSection`.
and this is both useless AND dangerous: configurations' anchors are important and must not be treated "dynamically" like this.

That's why this extension method is "missing".


