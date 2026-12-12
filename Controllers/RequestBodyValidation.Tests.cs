using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Controllers;

/// <summary>
/// Controller unit tests call actions directly and skip model validation. Under a nullable context MVC treats every
/// non-nullable reference property as implicitly [Required], which rejected optional fields with
/// 400 "The Until field is required". These tests go through MVC's metadata and validator instead.
/// </summary>
public class RequestBodyValidationTests
{
    private ServiceProvider services = null!;

    [OneTimeSetUp]
    public void SetUp() => services = new ServiceCollection().AddLogging().AddControllers().Services.BuildServiceProvider();

    [OneTimeTearDown]
    public void TearDown() => services.Dispose();

    private ModelMetadata PropertyMetadata(Type type, string property)
    {
        var provider = services.GetRequiredService<IModelMetadataProvider>();
        return provider.GetMetadataForProperty(type, property);
    }

    private ModelStateDictionary Validate(object model)
    {
        var validator = services.GetRequiredService<IObjectModelValidator>();
        var actionContext = new ActionContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = services } };
        validator.Validate(actionContext, null!, string.Empty, model);
        return actionContext.ModelState;
    }

    [TestCase(typeof(RecommendationPreferenceUpdate), nameof(RecommendationPreferenceUpdate.Until))]
    [TestCase(typeof(RecommendationPreferenceUpdate), nameof(RecommendationPreferenceUpdate.SnoozeMinutes))]
    [TestCase(typeof(FocusPin), nameof(FocusPin.ItemId))]
    public void OptionalFields_AreNotRequired(Type type, string property)
    {
        PropertyMetadata(type, property).IsRequired.Should().BeFalse();
    }

    [Test]
    public void Snooze_WithoutUntil_IsValid()
    {
        Validate(new RecommendationPreferenceUpdate { SnoozeMinutes = 120 }).IsValid.Should().BeTrue();
    }

    [Test]
    public void Disable_WithoutUntil_IsValid()
    {
        Validate(new RecommendationPreferenceUpdate { Disabled = true }).IsValid.Should().BeTrue();
    }

    [Test]
    public void FocusPin_OfAWholeKind_IsValid()
    {
        Validate(new FocusPin { Kind = "forge" }).IsValid.Should().BeTrue();
    }

    /// <summary>Real required fields stay required, so the check above is not vacuous.</summary>
    [Test]
    public void FocusPin_Kind_StaysRequired()
    {
        PropertyMetadata(typeof(FocusPin), nameof(FocusPin.Kind)).IsRequired.Should().BeTrue();
    }

    /// <summary>
    /// Guards the whole class of bug: every body type bound by a controller action may only have implicitly
    /// required reference properties (value types always bind to a default) that are listed here as really required.
    /// </summary>
    [Test]
    public void BodyTypes_OnlyRequireWhatIsListedAsRequired()
    {
        var reallyRequired = new HashSet<string> { $"{nameof(FocusPin)}.{nameof(FocusPin.Kind)}" };
        var provider = services.GetRequiredService<IModelMetadataProvider>();

        var required = BodyTypes()
            .SelectMany(type => provider.GetMetadataForProperties(type).Where(p => p.IsRequired && !p.ModelType.IsValueType).Select(p => $"{type.Name}.{p.Name}"))
            .ToList();

        required.Except(reallyRequired).Should().BeEmpty("optional properties must be declared nullable");
    }

    private static IEnumerable<Type> BodyTypes() => typeof(RecommendationController).Assembly.GetTypes()
        .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
        .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        .SelectMany(m => m.GetParameters())
        .Where(p => p.GetCustomAttribute<FromBodyAttribute>() != null || p.GetCustomAttribute<FromQueryAttribute>() != null)
        .Select(p => p.ParameterType)
        .Where(t => t.IsClass && t != typeof(string) && !t.IsArray && !t.IsGenericType)
        .Distinct();
}
