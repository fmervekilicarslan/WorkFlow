using System.Globalization;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace WorkFlow.Mvc.Services;

public sealed class TaskDueDateModelBinder : IModelBinder
{
    private static readonly string[] SupportedFormats = ["dd.MM.yyyy", "yyyy-MM-dd"];

    internal static bool TryParse(string value, out DateOnly date) =>
        DateOnly.TryParseExact(value.Trim(), SupportedFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public Task BindModelAsync(ModelBindingContext bindingContext)
    {
        var input = bindingContext.ValueProvider.GetValue(bindingContext.ModelName);
        if (input == ValueProviderResult.None) return Task.CompletedTask;
        bindingContext.ModelState.SetModelValue(bindingContext.ModelName, input);
        if (string.IsNullOrWhiteSpace(input.FirstValue)) bindingContext.Result = ModelBindingResult.Success(null);
        else if (TryParse(input.FirstValue, out var date)) bindingContext.Result = ModelBindingResult.Success(date);
        else bindingContext.ModelState.TryAddModelError(bindingContext.ModelName, "Geçerli bir son teslim tarihi girin.");
        return Task.CompletedTask;
    }
}
