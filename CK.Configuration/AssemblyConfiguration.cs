using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;

namespace CK.Core;

/// <summary>
/// Captures "DefaultAssembly" and "Assemblies" configurations hierarchically.
/// This is an immutable instance that can be obtained by <see cref="Create(IActivityMonitor, ImmutableConfigurationSection?)"/>
/// or by applying a subordinate configuration with <see cref="Apply(IActivityMonitor, ImmutableConfigurationSection?)"/>.
/// </summary>
public sealed class AssemblyConfiguration
{
    readonly string? _defaultAssemblyName;
    readonly IReadOnlyDictionary<string, string> _assemblies;
    readonly AssemblyConfiguration _parent;
    readonly bool _isLocked;

    internal AssemblyConfiguration( AssemblyConfiguration? parent, string? defaultAssemblyName, IReadOnlyDictionary<string, string> assemblies, bool isLocked )
    {
        _defaultAssemblyName = defaultAssemblyName;
        _assemblies = assemblies;
        _parent = parent ?? this;
        _isLocked = isLocked;
    }

    /// <summary>
    /// The empty configuration singleton.
    /// </summary>
    public readonly static AssemblyConfiguration Empty = new AssemblyConfiguration( null, null, ImmutableDictionary<string, string>.Empty, false );

    /// <summary>
    /// Gets whether this assembly configuration is locked.
    /// Once locked, subordinated configurations cannot alter the <see cref="DefaultAssembly"/> nor <see cref="Assemblies"/>.
    /// </summary>
    public bool IsLocked => _isLocked;

    /// <summary>
    /// Get the default assembly name.
    /// <para>
    /// This can be redefined by a subordinated section and resets with a "null" value. 
    /// </para>
    /// </summary>
    public string? DefaultAssembly => _defaultAssemblyName;

    /// <summary>
    /// Gets the registered assemblies and their respective alias.
    /// <para>
    /// New assemblies can always be added and aliases can be redefined by subordinated sections.
    /// </para>
    /// </summary>
    public IReadOnlyDictionary<string, string> Assemblies => _assemblies;

    /// <summary>
    /// Gets the parent configuration. The root is always the <see cref="Empty"/> one.
    /// </summary>
    public AssemblyConfiguration ParentConfiguration => _parent;

    /// <summary>
    /// Tries to resolve an alias or assembly name from this configuration.
    /// This reproduces the resolution used while loading type and can be used to preview
    /// its behavior and anticipate a missing assembly.
    /// </summary>
    /// <param name="nameOrAlias">The assembly or alias name. Can be the full assembly name (assembly identity information will be ignored).</param>
    /// <param name="fallbackAssembly">Optional fallback assembly.</param>
    /// <param name="isAlias">True if <paramref name="nameOrAlias"/> is an alias to the resulting name.</param>
    /// <param name="isDefaultAssembly">True if <paramref name="nameOrAlias"/> is the default assembly.</param>
    /// <returns>The resolved assembly name or null if this name or alias doesn't match a configured assembly.</returns>
    public string? TryResolveAssemblyName( ReadOnlySpan<char> nameOrAlias,
                                           Assembly? fallbackAssembly,
                                           out bool isAlias,
                                           out bool isDefaultAssembly,
                                           out bool isFallbackAssembly )
    {
        // Removes trailing assembly identity information (consider only the weak assembly name).
        int idxComma = nameOrAlias.IndexOf( ',' );
        if( idxComma > 0 ) nameOrAlias = nameOrAlias.Slice( 0, idxComma ).TrimEnd();

        // Before looking up anywher else, check the fallback if any to have a stable
        // isAliasAssembly output.
        var fallbackName = fallbackAssembly?.FullName;
        if( fallbackName != null
            && fallbackName.Length > nameOrAlias.Length
            && fallbackName[nameOrAlias.Length] == ','
            && fallbackName.AsSpan().StartsWith( nameOrAlias ) )
        {
            isAlias = false;
            isDefaultAssembly = false;
            isFallbackAssembly = true;
            return nameOrAlias.ToString();
        }
        isFallbackAssembly = false;
        // AsSpan can be called on a null string.
        if( nameOrAlias.SequenceEqual( _defaultAssemblyName.AsSpan() ) )
        {
            isAlias = false;
            isDefaultAssembly = true;
            return _defaultAssemblyName;
        }
        isDefaultAssembly = false;
        var alias = nameOrAlias.ToString();
        if( _assemblies.TryGetValue( alias, out var assemblyName ) )
        {
            isAlias = alias != assemblyName;
            isFallbackAssembly = false;
            return assemblyName;
        }
        // Last chance: lookup the assembly names.
        isAlias = false;
        return _assemblies.Values.FirstOrDefault( n => n == alias );
    }

    /// <summary>
    /// Tries to resolve a type name based on this assembly configuration.
    /// <para>
    /// This never throws: errors are emitted to the monitor.
    /// </para>
    /// <para>
    /// The <paramref name="typeName"/> is specified as:
    /// <list type="bullet">
    /// <item>
    /// A simple "nameOrFullName" or "nameOrFullName, assemblyName" (with a comma). When the "assemblyName" is specified,
    /// it must be the <see cref="DefaultAssembly"/> or appear in the <see cref="Assemblies"/>' keys.
    /// When the "assemblyName" is not specified the <see cref="DefaultAssembly"/> is used and must exist.
    /// </item>
    /// <item>
    /// If a dot '.' appears in the nameOrFullName, it is considered a full name.
    /// If <paramref name="allowOtherNamespace"/> is false (the default), the namespace MUST be the same as the <paramref name="typeNamespace"/>.
    /// </item>
    /// </list>
    /// If no dot '.' appears, then <paramref name="typeNamespace"/> will be prepended to obtain the full name.
    /// </para>
    /// </summary>
    /// <param name="monitor">The monitor to use.</param>
    /// <param name="typeName">The type name to resolve. When empty or whitespace, an error is logged and null is returned.</param>
    /// <param name="fallbackAssembly">
    /// Optional assembly from which types can always be loaded regardless of the configuration.
    /// To be loaded from this assembly, <paramref name="typeName"/> can specify its name or no assembly name at all.
    /// When no assembly name is specified, the <see cref="DefaultAssembly"/> (if any) and this fallback assembly are considered.
    /// </param>
    /// <param name="typeNamespace">
    /// Required namespace that will be prepended to the <paramref name="typeName"/> if there is no '.' in it.
    /// This must not be empty or whitespace.
    /// </param>
    /// <param name="isOptional">
    /// True to not emit an error if the type is not found. Must be used when an alternative is possible.
    /// This doesn't apply to the assembly loading: a non loadable assembly is always an error.
    /// </param>
    /// <param name="allowOtherNamespace">
    /// True to allow type names in other namespaces than <paramref name="typeNamespace"/>.
    /// </param>
    /// <param name="familyTypeNameSuffix">
    /// Type suffix that will be appended to the <paramref name="typeName"/> if it doesn't
    /// already end with it.
    /// <para>
    /// Example: with "Strategy", a "Simple" type name will be "SimpleStrategyConfiguration"
    /// (the default <paramref name="typeNameSuffix"/> being "Configuration").
    /// </para>
    /// </param>
    /// <param name="typeNameSuffix">
    /// Required type name suffix. This is automatically appended to <paramref name="typeName"/> if missing.
    /// </param>
    /// <param name="errorPrefix">Optional string that will be prepended to the logged error if any.</param>
    /// <param name="errorSuffix">Optional string that will appendend to the logged error if any.</param>
    /// <returns>The resolved type or null on error.</returns>
    public Type? TryResolveType( IActivityMonitor monitor,
                                 string typeName,
                                 string typeNamespace,
                                 bool isOptional = false,
                                 Assembly? fallbackAssembly = null,
                                 bool allowOtherNamespace = false,
                                 string? familyTypeNameSuffix = null,
                                 string typeNameSuffix = "Configuration",
                                 Func<string>? errorPrefix = null,
                                 Func<string>? errorSuffix = null )
    {
        Throw.CheckNotNullArgument( monitor );
        Throw.CheckArgument( string.IsNullOrWhiteSpace( typeNamespace ) is false );
        Throw.CheckNotNullArgument( typeNameSuffix );

        ReadOnlySpan<char> tName = typeName.AsSpan().Trim();
        if( tName.Length == 0 )
        {
            // Ignores isOptional here: this is a configuration error.
            monitor.Error( $"{errorPrefix?.Invoke()}Specified type name is invalid ('{typeName}').{errorSuffix?.Invoke()}" );
            return null;
        }

        #region Resolving assembly
        Assembly? assembly = null;
        int idxComma = tName.IndexOf( ',' );
        bool isUnnamedAssembly = idxComma < 0;
        if( isUnnamedAssembly )
        {
            if( _defaultAssemblyName == null )
            {
                if( fallbackAssembly == null )
                {
                    // Ignores isOptional here: this is a configuration error.
                    monitor.Error( $"{errorPrefix?.Invoke()}Type '{typeName}' doesn't specify any assembly and no DefaultAssembly exists.{errorSuffix?.Invoke()}" );
                    return null;
                }
            }
            else
            {
                // This AssemblyConfiguration is just a configuration: it doesn't hold an assembly.
                // The Assembly.Load has internal caching anyway.
                assembly = LoadAssembly( monitor, _defaultAssemblyName, errorPrefix, errorSuffix );
                if( assembly == null ) return null;
                if( assembly == fallbackAssembly ) fallbackAssembly = null;
            }
        }
        else
        {
            var nameOrAlias = tName.Slice( idxComma + 1 ).TrimStart();
            var assemblyName = TryResolveAssemblyName( nameOrAlias, fallbackAssembly, out _, out _, out var isFallBackAssembly );
            if( assemblyName == null )
            {
                monitor.Error( $"{errorPrefix?.Invoke()}Type '{typeName}' specifies assembly '{nameOrAlias}' that doesn't exist. " +
                                $"Defined Assemblies are '{_assemblies.Select( kv => kv.Value != kv.Key ? $"{kv.Key} -> {kv.Value}" : kv.Value ).Concatenate( "', '" )}'" +
                                $"{(_defaultAssemblyName == null ? "" : $", DefaultAssembly is '{_defaultAssemblyName}'.")}{errorSuffix?.Invoke()}" );
                return null;
            }
            tName = tName.Slice( 0, idxComma ).TrimEnd();
            assembly = isFallBackAssembly
                            ? fallbackAssembly
                            : LoadAssembly( monitor, assemblyName, errorPrefix, errorSuffix );
            if( assembly == null ) return null;
        }
        #endregion

        Throw.DebugAssert( "assembly == null ==> isDefaultAssembly (and there is no default but we have a fallbackDefaultAssembly).",
                           assembly != null || isUnnamedAssembly );

        bool hasNamespace = tName.Contains( '.' );
        if( hasNamespace && !allowOtherNamespace
            && (tName.Length < typeNamespace.Length || tName[typeNamespace.Length] != '.' || !tName.StartsWith( typeNamespace )) )
        {
            monitor.Error( $"{errorPrefix?.Invoke()}Type '{typeName}' must not specify a namespace or be in '{typeNamespace}' namespace.{errorSuffix?.Invoke()}" );
            return null;
        }
        bool hasSuffix = tName.EndsWith( typeNameSuffix );
        if( !hasSuffix && !string.IsNullOrEmpty( familyTypeNameSuffix ) )
        {
            bool hasFamilySuffix = tName.EndsWith( familyTypeNameSuffix );
            if( !hasFamilySuffix ) typeNameSuffix = $"{familyTypeNameSuffix}{typeNameSuffix}";
        }
        string finalTypeName = hasNamespace
                                ? (hasSuffix ? tName.ToString() : $"{tName}{typeNameSuffix}")
                                : (hasSuffix ? $"{typeNamespace}.{tName}" : $"{typeNamespace}.{tName}{typeNameSuffix}");

        if( assembly == null )
        {
            Throw.DebugAssert( isUnnamedAssembly && _defaultAssemblyName == null && fallbackAssembly != null );
            return LoadType( monitor, fallbackAssembly, null, finalTypeName, isOptional, errorPrefix, errorSuffix );
        }
        if( isUnnamedAssembly && fallbackAssembly != null )
        {
            return LoadType( monitor, assembly, fallbackAssembly, finalTypeName, isOptional, errorPrefix, errorSuffix );
        }
        return LoadType( monitor, assembly, null, finalTypeName, isOptional, errorPrefix, errorSuffix );
    }

    static Type? LoadType( IActivityMonitor monitor,
                           Assembly a1,
                           Assembly? a2,
                           string finalTypeName,
                           bool isOptional,
                           Func<string>? errorPrefix,
                           Func<string>? errorSuffix )
    {
        var t = SafeGetType( monitor, a1, finalTypeName );
        if( t == null && a2 != null ) t = SafeGetType( monitor, a2, finalTypeName );
        if( t == null && !isOptional )
        {
            monitor.Error( $"{errorPrefix?.Invoke()}" +
                            $"Unable to locate '{finalTypeName}' type from '{a1}'" +
                            $"{(a2 != null ? $" and '{a2}'" : "")}." +
                            $"{errorSuffix?.Invoke()}" );
        }
        return t;

        static Type? SafeGetType( IActivityMonitor monitor,
                                  Assembly assembly,
                                  string finalTypeName )
        {
            try
            {
                return assembly.GetType( finalTypeName, throwOnError: false );
            }
            catch( Exception ex )
            {
                monitor.Info( $"While getting type '{finalTypeName}' from '{assembly}'.", ex );
                return null;
            }
        }
    }

    static Assembly? LoadAssembly( IActivityMonitor monitor, string name, Func<string>? errorPrefix, Func<string>? errorSuffix )
    {
        try
        {
            return Assembly.Load( name );
        }
        catch( Exception ex )
        {
            monitor.Error( $"{errorPrefix?.Invoke()}While loading assembly '{name}'.{errorSuffix?.Invoke()}", ex );
            return null;
        }
    }

    /// <summary>
    /// Tries to apply the given <paramref name="configuration"/> section to this <see cref="AssemblyConfiguration"/> and
    /// returns a new assembly configuration or null on error.
    /// </summary>
    /// <param name="monitor">The monitor to use.</param>
    /// <param name="configuration">The configuration to apply.</param>
    /// <returns>This or a new assembly configuration or null on error.</returns>
    public AssemblyConfiguration? Apply( IActivityMonitor monitor, ImmutableConfigurationSection? configuration )
    {
        Throw.CheckNotNullArgument( monitor );
        if( configuration == null || !configuration.HasChildren ) return this;
        string? defName = null;
        bool defRemoved = false;
        bool isLocked = _isLocked;
        Dictionary<string, string>? assemblies = null;
        bool success = true;
        using( monitor.OnError( () => success = false ) )
        {
            var cDef = configuration.TryGetSection( "DefaultAssembly" );
            if( cDef != null )
            {
                if( isLocked )
                {
                    WarnOnLocked( monitor, cDef.Path );
                }
                else
                {
                    var name = cDef.Value;
                    if( string.IsNullOrWhiteSpace( name ) )
                    {
                        monitor.Warn( $"Configuration '{cDef.Path}': invalid empty DefaultAssembly. Ignored." );
                    }
                    else
                    {
                        if( defRemoved = (name == "null") )
                        {
                            defName = null;
                        }
                        else
                        {
                            defName = name;
                        }
                    }
                }
            }
            var cAss = configuration.TryGetSection( "Assemblies" );
            if( cAss != null )
            {
                if( _isLocked )
                {
                    WarnOnLocked( monitor, cAss.Path );
                }
                else
                {
                    var currentAssemblies = _assemblies;
                    HandleAssemblies( monitor, ref assemblies, cAss, ref isLocked, ref currentAssemblies );
                }
            }
        }
        if( !success )
        {
            return null;
        }
        if( !_isLocked )
        {
            var newDef = defName ?? (defRemoved ? null : _defaultAssemblyName);
            if( newDef != _defaultAssemblyName || assemblies != null || isLocked )
            {
                return new AssemblyConfiguration( this, newDef, assemblies ?? _assemblies, isLocked );
            }
        }
        return this;

    }

    /// <summary>
    /// Tries to resolve a <see cref="AssemblyConfiguration"/> for the given <paramref name="configuration"/> section: the
    /// "Assemblies" and "DefaultAssembly" of the "Defaults" sections above it (from the root down) and its own ones
    /// (see <see cref="ConfigurationSectionExtension.ResolveAllSectionWithDistance(ImmutableConfigurationSection, string)"/>).
    /// An "Assemblies" that locks the assemblies (<c>"IsLocked"</c>, <c>"Locked"</c> or <c>"Lock"</c>) ignores (with a
    /// warning) the "Assemblies" and "DefaultAssembly" below it.
    /// </summary>
    /// <param name="monitor">The monitor to use.</param>
    /// <param name="configuration">The configuration to analyze. When null, <see cref="Empty"/> is returned.</param>
    /// <returns>The assembly configuration or null on error.</returns>
    public static AssemblyConfiguration? Resolve( IActivityMonitor monitor, ImmutableConfigurationSection? configuration )
    {
        Throw.CheckNotNullArgument( monitor );
        if( configuration == null ) return Empty;
        bool isLocked = false;
        Dictionary<string, string>? assemblies = null;
        int lockedDistance = -1;
        bool success = true;
        using( monitor.OnError( () => success = false ) )
        {
            foreach( var (c, d) in configuration.ResolveAllSectionWithDistance( "Assemblies" ) )
            {
                var currentAssemblies = Empty._assemblies;
                HandleAssemblies( monitor, ref assemblies, c, ref isLocked, ref currentAssemblies );
                if( isLocked && lockedDistance < 0 ) lockedDistance = d;
                // When isLocked is true, continue so that warning can be emitted on skipped "Assemblies".
            }
        }
        if( !success )
        {
            return null;
        }
        // The nearest "DefaultAssembly", at or above the locking "Assemblies" if any.
        string? defaultAssembly = null;
        foreach( var (c, d) in configuration.ResolveAllSectionWithDistance( "DefaultAssembly" ) )
        {
            if( lockedDistance >= 0 && d < lockedDistance )
            {
                WarnOnLocked( monitor, c.Path );
            }
            else
            {
                defaultAssembly = c.Value;
            }
        }
        return new AssemblyConfiguration( Empty, defaultAssembly, assemblies ?? Empty._assemblies, isLocked );
    }

    /// <summary>
    /// Creates an assembly configuration from values that a configuration model has read (along its levels: the
    /// nearest level wins per entry). The result is never <see cref="IsLocked"/>: a configuration seals a section
    /// with <c>"SealedSection": true</c>.
    /// </summary>
    /// <param name="monitor">The monitor to use.</param>
    /// <param name="defaultAssembly">The default assembly name, if any.</param>
    /// <param name="assemblies">
    /// The allowed assemblies: each assembly name to its alias (an empty alias is the name itself). An alias must not
    /// contain a comma and must be used by one assembly only.
    /// </param>
    /// <returns>The assembly configuration or null on error.</returns>
    public static AssemblyConfiguration? Create( IActivityMonitor monitor, string? defaultAssembly, IReadOnlyDictionary<string, string>? assemblies )
    {
        Throw.CheckNotNullArgument( monitor );
        if( string.IsNullOrWhiteSpace( defaultAssembly ) ) defaultAssembly = null;
        if( assemblies == null || assemblies.Count == 0 )
        {
            return defaultAssembly == null ? Empty : new AssemblyConfiguration( Empty, defaultAssembly, Empty._assemblies, false );
        }
        bool success = true;
        var byAlias = new Dictionary<string, string>();
        foreach( var (name, a) in assemblies )
        {
            if( string.IsNullOrWhiteSpace( name ) )
            {
                monitor.Error( "Invalid assembly configuration: an assembly name is empty." );
                success = false;
                continue;
            }
            var alias = string.IsNullOrWhiteSpace( a ) ? name : a;
            if( alias.Contains( ',' ) )
            {
                monitor.Error( $"Invalid assembly configuration: the alias '{alias}' of the assembly '{name}' must not contain a comma." );
                success = false;
            }
            else if( !byAlias.TryAdd( alias, name ) )
            {
                monitor.Error( $"Invalid assembly configuration: the alias '{alias}' is used by the assemblies '{byAlias[alias]}' and '{name}'." );
                success = false;
            }
        }
        return success ? new AssemblyConfiguration( Empty, defaultAssembly, byAlias, false ) : null;
    }

    /// <summary>
    /// Tries to create a <see cref="AssemblyConfiguration"/> from the given <paramref name="configuration"/> section.
    /// Configurations above the <paramref name="configuration"/> are analyzed (and may have locked any Assembly modification).
    /// </summary>
    /// <param name="monitor">The monitor to use.</param>
    /// <param name="configuration">The configuration to analyze. When null, <see cref="Empty"/> is returned.</param>
    /// <returns>The assembly configuration or null on error.</returns>
    [Obsolete( "The implicit scope inheritance is deprecated: use Resolve (the \"Defaults\" sections above)." )]
    public static AssemblyConfiguration? Create( IActivityMonitor monitor, ImmutableConfigurationSection? configuration )
    {
        Throw.CheckNotNullArgument( monitor );
        if( configuration == null ) return Empty;
        bool isLocked = false;
        Dictionary<string, string>? assemblies = null;
        // First, use LookupAllSection to handle "Assemblies:IsLocked" (or "Assemblies:Locked" or "Assemblies:Lock")
        // definition from the top most "Assemblies" that sets it to true.
        ImmutableConfigurationSection? locked = null;
        int lockedDistance = -1;
        bool success = true;
        using( monitor.OnError( () => success = false ) )
        {
            foreach( var (c, d) in configuration.LookupAllSectionWithDistance( "Assemblies" ) )
            {
                var currentAssemblies = Empty._assemblies;
                HandleAssemblies( monitor, ref assemblies, c, ref isLocked, ref currentAssemblies );
                if( isLocked && locked == null )
                {
                    locked = c;
                    lockedDistance = d;
                }
                // When isLocked is true, continue so that warning can be emitted on skipped "Assemblies".
            }
        }
        // If an error has been signaled, stops.
        if( !success )
        {
            return null;
        }
        // If a "Assembly:IsLocked" has been found above, looks up the "DefaultAssembly" from it (skip any configuration below),
        // else starts from this configuration.
        string? defaultAssembly = configuration.TryLookupValue( "DefaultAssembly", out var defDistance );
        if( locked != null && locked != configuration )
        {
            defaultAssembly = locked.TryLookupValue( "DefaultAssembly" );
            Throw.DebugAssert( lockedDistance > 0 );
            int delta = lockedDistance - defDistance;
            if( delta > 0 )
            {
                WarnOnLocked( monitor, configuration.GetParentPath( delta ) );
            }
        }
        else
        {
            defaultAssembly = configuration.TryLookupValue( "DefaultAssembly" );
        }
        return new AssemblyConfiguration( Empty, defaultAssembly, assemblies ?? Empty._assemblies, isLocked );
    }

    static void HandleAssemblies( IActivityMonitor monitor,
                                  ref Dictionary<string, string>? assemblies,
                                  ImmutableConfigurationSection c,
                                  ref bool isLocked,
                                  ref IReadOnlyDictionary<string, string> currentAssemblies )
    {
        if( isLocked )
        {
            WarnOnLocked( monitor, c.Path );
            return;
        }
        // Fist try on the "Assemblies" section itself.
        // If we find a Value, it's an assembly -> assembly or the value may be "IsLocked" (or "Locked" or "Lock").
        // If we find a {Assembly:xxx(,Alias:yyyy)?} it's an assembly alias/assembly -> assembly (that
        // may also contain a "IsLocked: true" (or "Locked" or "Lock").
        if( TryAddAssemblyEntry( monitor, ref assemblies, c, ref currentAssemblies, ref isLocked, c.GetParentPath() ) )
        {
            return;
        }
        // If the section has chidren, then it must be an array of assembly entries
        // or pairs of "Alias": "Assembly" or an array of assembly entries.
        // In all of these "IsLocked" is handled.
        if( c.HasChildren )
        {
            foreach( var child in c.GetChildren() )
            {
                if( !child.Exists() ) continue;
                if( int.TryParse( child.Key, out var _ ) )
                {
                    // Allows "IsLocked" to appear in the array or a "IsLocked: true" in a {} whether there's also
                    // ""Assembly/Alias" or not.
                    if( !TryAddAssemblyEntry( monitor, ref assemblies, child, ref currentAssemblies, ref isLocked, c.GetParentPath() ) )
                    {
                        WarnUreadable( monitor, child );
                    }
                }
                else
                {
                    var assembly = child.Key.Trim();
                    // Allows a "IsLocked: true" to occur among the assemblies.
                    if( IsLockedTerm( assembly ) )
                    {
                        ParseIsLockedBooleanValue( monitor, c, ref isLocked, c.GetParentPath(), child.Value );
                    }
                    else if( assembly.Length == 0 )
                    {
                        monitor.Error( $"Configuration '{c.Path}': invalid assembly name." );
                    }
                    else
                    {
                        var alias = child.Value;
                        if( string.IsNullOrWhiteSpace( alias ) )
                        {
                            monitor.Error( $"Configuration '{c.Path}': must have a alias name value, no subordinated configuration is allowed." );
                        }
                        else
                        {
                            AddAssembly( monitor, ref assemblies, c, ref currentAssemblies, alias, assembly );
                        }
                    }
                }
            }
        }
        else
        {
            WarnUreadable( monitor, c );
        }

        static void WarnUreadable( IActivityMonitor monitor, ImmutableConfigurationSection c )
        {
            monitor.Warn( $"Configuration '{c.Path}': unable to read an assembly name, an assembly name and an alias or a list of such entries. Ignored." );
        }

    }

    // Returns whether a "IsLocked: true/false" has been handled.
    static bool HandleIsLocked( IActivityMonitor monitor, ImmutableConfigurationSection c, ref bool isLocked, ReadOnlySpan<char> lockSectionPath )
    {
        var value = c["IsLocked"] ?? c["Locked"] ?? c["Lock"];
        if( value != null )
        {
            ParseIsLockedBooleanValue( monitor, c, ref isLocked, lockSectionPath, value );
            return true;
        }
        return false;
    }

    static void ParseIsLockedBooleanValue( IActivityMonitor monitor,
                                           ImmutableConfigurationSection c,
                                           ref bool isLocked,
                                           ReadOnlySpan<char> lockSectionPath,
                                           string? value )
    {
        if( !bool.TryParse( value, out var newLock ) )
        {
            monitor.Warn( $"Invalid '{c}:IsLocked' (or 'Locked' or 'Lock') value '{value}'. In doubt, considering it to be 'true'." );
            newLock = true;
        }
        if( !isLocked && newLock )
        {
            monitor.Info( $"Allowed assemblies are locked below '{lockSectionPath}'." );
            isLocked = true;
        }
    }

    static bool IsLockedTerm( string value )
    {
        return value.Equals( "IsLocked", StringComparison.OrdinalIgnoreCase )
                || value.Equals( "Locked", StringComparison.OrdinalIgnoreCase )
                || value.Equals( "Lock", StringComparison.OrdinalIgnoreCase );
    }

    static void WarnOnLocked( IActivityMonitor monitor, ReadOnlySpan<char> ignoredPath )
    {
        monitor.Warn( $"Assemblies is locked. Ignoring '{ignoredPath}'." );
    }

    static bool TryAddAssemblyEntry( IActivityMonitor monitor,
                                     ref Dictionary<string, string>? assemblies,
                                     ImmutableConfigurationSection c,
                                     ref IReadOnlyDictionary<string, string> currentAssemblies,
                                     ref bool isLocked,
                                     ReadOnlySpan<char> lockSectionPath )
    {
        string? alias = null;
        var assembly = c.Value;
        if( !string.IsNullOrWhiteSpace( assembly ) )
        {
            // Allows "Assemblies: IsLocked".
            if( IsLockedTerm( assembly ) )
            {
                if( !isLocked )
                {
                    isLocked = true;
                    monitor.Info( $"Allowed assemblies are locked below '{lockSectionPath}'." );
                }
                return true;
            }
            alias = assembly;
        }
        else if( c.HasChildren )
        {
            assembly = c["Assembly"];
            if( !string.IsNullOrWhiteSpace( assembly ) )
            {
                alias = c["Alias"];
                if( string.IsNullOrWhiteSpace( alias ) )
                {
                    alias = assembly;
                }
                else
                {
                    if( alias.Contains( ',' ) )
                    {
                        // Don't Error: unreadable configuration are skipped.
                        monitor.Warn( $"Assembly '{c.Path}:Alias':'{alias}' must not contain a comma." );
                        return false;
                    }
                }
            }
            // Allows a "IsLocked: true" to occur.
            // If we only read the "IsLocked" and there is no "Assembly", this is handled.
            if( HandleIsLocked( monitor, c, ref isLocked, lockSectionPath ) && alias == null )
            {
                return true;
            }
        }
        if( alias == null )
        {
            // Nothing has been handled.
            return false;
        }
        AddAssembly( monitor, ref assemblies, c, ref currentAssemblies, alias, assembly );
        return true;
    }

    static void AddAssembly( IActivityMonitor monitor,
                             ref Dictionary<string, string>? assemblies,
                             ImmutableConfigurationSection c,
                             ref IReadOnlyDictionary<string, string> currentAssemblies,
                             string alias,
                             string? assembly )
    {
        assembly ??= alias;
        if( currentAssemblies.TryGetValue( alias, out var assemblyExists ) )
        {
            if( assemblyExists.Equals( assembly, StringComparison.OrdinalIgnoreCase ) )
            {
                monitor.Info( $"Configuration '{c.Path}': assembly '{alias} -> {assembly}' already exists." );
            }
            else
            {
                monitor.Info( $"Configuration '{c.Path}': existing assembly '{alias} -> {assemblyExists}' is now mapped to ' -> {assembly}'." );
                assemblies ??= new Dictionary<string, string>( currentAssemblies );
                assemblies[alias] = assembly;
                currentAssemblies = assemblies;
            }
        }
        else
        {
            monitor.Info( $"Added assembly '{alias} -> {assembly}' from '{c.Path}'." );
            assemblies ??= new Dictionary<string, string>( currentAssemblies );
            assemblies.Add( alias, assembly );
            currentAssemblies = assemblies;
        }
    }
}
