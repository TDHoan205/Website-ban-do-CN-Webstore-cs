using FluentValidation;

namespace Webstore.Validators
{
    /// <summary>
    /// Giới hạn độ dài tin nhắn gửi tới chat AI để tránh abuse/prompt quá lớn.
    /// </summary>
    public class ChatMessageRequestValidator : AbstractValidator<Webstore.Controllers.ChatMessageRequest>
    {
        public ChatMessageRequestValidator()
        {
            RuleFor(x => x.Message)
                .NotEmpty().WithMessage("Tin nhắn không được để trống.")
                .MaximumLength(2000).WithMessage("Tin nhắn tối đa 2000 ký tự.");
        }
    }
}
