using FluentValidation;
using WeakAppWrapper.WebApi.Models;

namespace WeakAppWrapper.WebApi.Api;

public abstract class ReadingFilterQueryParametersValidator<T> : AbstractValidator<T>
    where T : ReadingFilterQueryParameters
{
    protected ReadingFilterQueryParametersValidator()
    {
        RuleFor(parameters => parameters.MetricKey)
            .Must(value => string.IsNullOrWhiteSpace(value) || MetricCatalog.TryParse(value, out _))
            .WithMessage("Supported metric keys are co2, pm25, humidity, energy, and motionDetected.")
            .OverridePropertyName("metricKey");
    }
}
