using CK.Core;
using Shouldly;
using NUnit.Framework;
using StrategyPlugin;
using System.Collections.Generic;
using static CK.Testing.MonitorTestHelper;

namespace CK.Configuration.Tests;

[TestFixture]
public class AssemblyConfigurationTests
{
    private const string WithAQNName = "With AQN type name";
    private const string WithTypeNameOnly = "With type name only";

    [TestCase( WithAQNName )]
    [TestCase( WithTypeNameOnly )]
    public void type_name_only_lookup_use_the_DefaultAssembly( string nameKind )
    {
        var m = new MutableConfigurationSection( "A" );
        m["DefaultAssembly"] = "StrategyPlugin";
        var c = new ImmutableConfigurationSection( m );
        var a = AssemblyConfiguration.Create( TestHelper.Monitor, c );
        Throw.DebugAssert( a != null );

        var typeName = nameKind == WithAQNName
                        ? typeof( CompositeStrategy ).AssemblyQualifiedName!
                        : "CompositeStrategy";
        var t = a.TryResolveType( TestHelper.Monitor,
                                  typeName,
                                  typeNamespace: "StrategyPlugin",
                                  // Below are the default values (here for documentation purposes):
                                  isOptional: false,
                                  fallbackAssembly: null,
                                  allowOtherNamespace: false,
                                  familyTypeNameSuffix: null,
                                  typeNameSuffix: "Configuration",
                                  errorPrefix: null,
                                  errorSuffix: null );
        t.ShouldNotBeNull();
    }

    [TestCase( "No DefaultAssembly", WithAQNName )]
    [TestCase( "No DefaultAssembly", WithTypeNameOnly )]
    [TestCase( "DefaultAssembly is another one", WithAQNName )]
    [TestCase( "DefaultAssembly is another one", WithTypeNameOnly )]
    public void type_name_lookup_can_use_the_fallbackDefaultAssembly_even_when( string cause, string nameKind )
    {
        var m = new MutableConfigurationSection( "A" );
        if( cause == "DefaultAssembly is another one" )
        {
            m["DefaultAssembly"] = "ConsumerB.Plugins";
        }

        var typeName = nameKind == WithAQNName
                        ? typeof( CompositeStrategy ).AssemblyQualifiedName!
                        : "CompositeStrategy";

        var c = new ImmutableConfigurationSection( m );
        var a = AssemblyConfiguration.Create( TestHelper.Monitor, c );
        Throw.DebugAssert( a != null );
        var t = a.TryResolveType( TestHelper.Monitor, typeName, typeNamespace: "StrategyPlugin", fallbackAssembly: typeof( IStrategy ).Assembly );
        t.ShouldNotBeNull();
    }

    [TestCase( WithAQNName )]
    [TestCase( WithTypeNameOnly )]
    public void type_name_lookup_can_use_the_alias_or_the_assembly_name( string nameKind )
    {
        var m = new MutableConfigurationSection( "A" );
        m["Assemblies:0:Assembly"] = "StrategyPlugin";
        m["Assemblies:0:Alias"] = "Strat";

        var typeName = nameKind == WithAQNName
                        ? typeof( CompositeStrategy ).AssemblyQualifiedName!
                        : "CompositeStrategy, Strat";

        var c = new ImmutableConfigurationSection( m );
        var a = AssemblyConfiguration.Create( TestHelper.Monitor, c );
        Throw.DebugAssert( a != null );
        var t = a.TryResolveType( TestHelper.Monitor, typeName, typeNamespace: "StrategyPlugin", fallbackAssembly: typeof( IStrategy ).Assembly );
        t.ShouldNotBeNull();
    }

    [TestCase( false )]
    [TestCase( true )]
    public void AssemblyConfiguration_lock_with_or_without_placeholder( bool usePlaceholder )
    {
        var raw = """
                  {
                      // Top1
                      "DefaultAssembly": "ConsumerB.Plugins",
                      "Type": "ExtensibleComposite",
                      "Strategies":
                      [
                          {
                              // Top2
                              "Type": "ExtensibleComposite",
                              "Strategies": [
                                  {
                                      "Type": "ESimple"
                                  },
                                  {
                                      // Top3
                                      "Type": "Placeholder",
                                      // Bottom3
                                  },
                                  {
                                      "Type": "ESimple"
                                  }
                              ],
                              // Bottom2
                          }
                      ],
                      // Bottom1
                  }
                  """;

        foreach( var form in new[] { """ "Assemblies":"IsLocked", """,
                                     """ "Assemblies":"Locked", """,
                                     """ "Assemblies":"Lock", """,
                                     """ "Assemblies":{ "IsLocked": true }, """,
                                     """ "Assemblies":{ "Locked": true }, """,
                                     """ "Assemblies":{ "Lock": true }, """,
                                     """ "Assemblies":[ "Locked" ], """,
                                     """ "Assemblies":[ "Locked", "ConsumerA.Strategy" ], """,
                                     """ "Assemblies":[ "IsLocked", "ConsumerA.Strategy" ], """,
                                     """ "Assemblies":[ "Lock", "ConsumerA.Strategy" ], """} )
        {
            var ignoredPath = usePlaceholder
                                ? "Assemblies is locked. Ignoring 'Root:Strategies:0:Strategies:1:<Dynamic>:Assemblies'."
                                : "Assemblies is locked. Ignoring 'Root:Strategies:0:Strategies:1:Assemblies'.";
            Run( raw.Replace( "// Top1", form ),
                 usePlaceholder,
                 "Allowed assemblies are locked below 'Root'.",
                 ignoredPath,
                 form.Contains( "ConsumerA.Plugin" ) );
            Run( raw.Replace( "// Bottom1", form ),
                 usePlaceholder,
                 "Allowed assemblies are locked below 'Root'.",
                 ignoredPath,
                 form.Contains( "ConsumerA.Plugin" ) );

            Run( raw.Replace( "// Top2", form ),
                 usePlaceholder,
                 "Allowed assemblies are locked below 'Root:Strategies:0'.",
                 ignoredPath,
                 form.Contains( "ConsumerA.Plugin" ) );
            Run( raw.Replace( "// Bottom2", form ),
                 usePlaceholder,
                 "Allowed assemblies are locked below 'Root:Strategies:0'.",
                 ignoredPath,
                 form.Contains( "ConsumerA.Plugin" ) );

            // We cannot inject in Top3 when also injecting the "Assemblies": "Plugin, Disallowed"
            // Top3, above the placeholder, can only be tested with the placeholder replacement.
            if( usePlaceholder )
            {
                Run( raw.Replace( "// Top3", form ),
                     usePlaceholder,
                     "Allowed assemblies are locked below 'Root:Strategies:0:Strategies:1'.",
                     ignoredPath,
                     form.Contains( "ConsumerA.Plugin" ) );

                Run( raw.Replace( "// Bottom3", form ),
                     usePlaceholder,
                     "Allowed assemblies are locked below 'Root:Strategies:0:Strategies:1'.",
                     ignoredPath,
                     form.Contains( "ConsumerA.Plugin" ) );
            }

        }

        static void Run( string raw,
                         bool usePlaceholder,
                         string expectedInfo,
                         string expectedWarn,
                         bool withConsumerA )
        {
            if( !usePlaceholder )
            {
                if( withConsumerA )
                {
                    raw = raw.Replace( @"""Type"": ""Placeholder""", @"""Assemblies"": ""Plugin, Disallowed"", ""Type"": ""AnotherSimpleStrategy, ConsumerA.Strategy""" );
                }
                else
                {
                    raw = raw.Replace( @"""Type"": ""Placeholder""", @"""Assemblies"": ""Plugin, Disallowed"", ""Type"": ""ESimple""" );
                }
            }
            using( TestHelper.Monitor.CollectTexts( out var logs ) )
            {
                var config = ImmutableConfigurationSection.CreateFromJson( "Root", raw );
                var builder = new TypedConfigurationBuilder();
                ExtensibleStrategyConfiguration.AddResolver( builder );
                var sC = builder.Create<ExtensibleStrategyConfiguration>( TestHelper.Monitor, config );
                Throw.DebugAssert( sC != null );
                if( usePlaceholder )
                {
                    var patch = new MutableConfigurationSection( "Root:Strategies:0:Strategies:1:<Dynamic>" );
                    patch["Assemblies"] = "Plugin, Disallowed";
                    patch["Type"] = "ESimple";
                    sC = sC.SetPlaceholder( TestHelper.Monitor, patch );
                    Throw.DebugAssert( sC != null );
                }
                logs.ShouldContain( expectedInfo );
                logs.ShouldContain( expectedWarn );
            }
        }
    }

    [Test]
    public void Create_from_values()
    {
        var a = AssemblyConfiguration.Create( TestHelper.Monitor, "StrategyPlugin", new Dictionary<string, string> { { "ConsumerB.Plugins", "B" }, { "Other", "" } } );
        a.ShouldNotBeNull();
        a.IsLocked.ShouldBeFalse();
        a.DefaultAssembly.ShouldBe( "StrategyPlugin" );
        a.TryResolveAssemblyName( "B", null, out var isAlias, out _, out _ ).ShouldBe( "ConsumerB.Plugins" );
        isAlias.ShouldBeTrue();
        a.TryResolveAssemblyName( "Other", null, out isAlias, out _, out _ ).ShouldBe( "Other" );
        isAlias.ShouldBeFalse();
        a.TryResolveType( TestHelper.Monitor, "CompositeStrategy", typeNamespace: "StrategyPlugin" ).ShouldNotBeNull();

        AssemblyConfiguration.Create( TestHelper.Monitor, null, null ).ShouldBeSameAs( AssemblyConfiguration.Empty );

        using( TestHelper.Monitor.CollectTexts( out var logs ) )
        {
            AssemblyConfiguration.Create( TestHelper.Monitor, null, new Dictionary<string, string> { { "X", "A" }, { "Y", "A" } } ).ShouldBeNull();
            logs.ShouldContain( "Invalid assembly configuration: the alias 'A' is used by the assemblies 'X' and 'Y'." );
            AssemblyConfiguration.Create( TestHelper.Monitor, null, new Dictionary<string, string> { { "X", "A,B" } } ).ShouldBeNull();
            logs.ShouldContain( "Invalid assembly configuration: the alias 'A,B' of the assembly 'X' must not contain a comma." );
        }
    }
}
