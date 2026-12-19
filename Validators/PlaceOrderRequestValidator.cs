using FluentValidation;
using Webstore.Models;

namespace Webstore.Validators
{
    /// <summary>
    /// Quy tắc đặt hàng chi tiết hơn DataAnnotation trên PlaceOrderRequest.
    /// Được chạy tự động bởi FluentValidationActionFilter trước khi vào action.
    /// </summary>
    public class PlaceOrderRequestValidator : AbstractValidator<PlaceOrderRequest>
    {
        private static readonly string[] AllowedPaymentMethods = { "qr", "vnpay", "cod" };

        public PlaceOrderRequestValidator()
        {
            RuleFor(x => x.CustomerName)
                .NotEmpty().WithMessage("Vui lòng nhập họ và tên.")
                .Length(2, 100).WithMessage("Họ và tên phải từ 2 đến 100 ký tự.");

            RuleFor(x => x.CustomerPhone)
                .NotEmpty().WithMessage("Vui lòng nhập số điện thoại.")
                .Matches(@"^0\d{9}$").WithMessage("Số điện thoại không hợp lệ (10 chữ số, bắt đầu bằng 0).");

            RuleFor(x => x.CustomerAddress)
                .NotEmpty().WithMessage("Vui lòng nhập địa chỉ giao hàng.")
                .Length(10, 200).WithMessage("Địa chỉ phải từ 10 đến 200 ký tự.");

            RuleFor(x => x.Notes)
                .MaximumLength(500).WithMessage("Ghi chú không được vượt quá 500 ký tự.");

            RuleFor(x => x.PaymentMethod)
                .Must(m => string.IsNullOrWhiteSpace(m) || AllowedPaymentMethods.Contains(m.Trim().ToLowerInvariant()))
                .WithMessage("Phương thức thanh toán không hợp lệ.");

            RuleFor(x => x.SelectedProductIds)
                .Must(ids => ids == null || ids.All(id => id > 0))
                .WithMessage("Danh sách sản phẩm chọn mua không hợp lệ.");

            RuleFor(x => x.SelectedVariantIds)
                .Must(ids => ids == null || ids.All(id => id >= 0))
                .WithMessage("Danh sách biến thể chọn mua không hợp lệ.");
        }
    }
}
