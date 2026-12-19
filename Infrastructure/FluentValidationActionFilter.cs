using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Webstore.Infrastructure
{
    /// <summary>
    /// Tự động chạy FluentValidation cho mọi tham số action là [FromBody]/[FromQuery]...
    /// Lỗi được đưa vào ModelState để controller xử lý như DataAnnotation (ModelState.IsValid).
    /// </summary>
    public sealed class FluentValidationActionFilter : IAsyncActionFilter
    {
        private readonly IServiceProvider _services;

        public FluentValidationActionFilter(IServiceProvider services)
        {
            _services = services;
        }

        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            foreach (var argument in context.ActionArguments)
            {
                if (argument.Value is null) continue;

                var validatorType = typeof(IValidator<>).MakeGenericType(argument.Value.GetType());
                if (_services.GetService(validatorType) is not IValidator validator) continue;

                var validationContext = new ValidationContext<object>(argument.Value);
                var result = await validator.ValidateAsync(validationContext, context.HttpContext.RequestAborted);

                if (result.IsValid) continue;

                foreach (var error in result.Errors)
                {
                    var key = string.IsNullOrEmpty(error.PropertyName)
                        ? argument.Key
                        : $"{argument.Key}.{error.PropertyName}";
                    context.ModelState.AddModelError(key, error.ErrorMessage);
                }
            }

            await next();
        }
    }
}
