using Microsoft.EntityFrameworkCore;
using Webstore.Data;
using Webstore.Models;
using Webstore.Data.Repositories;

namespace Webstore.Services
{

    public class OrderService : IOrderService
    {
        private readonly IOrderRepository _orderRepo;
        private readonly IRepository<OrderItem> _orderItemRepo;
        private readonly ICartService _cartService;
        private readonly ApplicationDbContext _context;

        public OrderService(IOrderRepository orderRepo, IRepository<OrderItem> orderItemRepo, ICartService cartService, ApplicationDbContext context)
        {
            _orderRepo = orderRepo;
            _orderItemRepo = orderItemRepo;
            _cartService = cartService;
            _context = context;
        }

        public async Task<Order> CreateOrderAsync(PlaceOrderRequest request, int? accountId, List<CartItem>? preloadedCartItems = null)
        {
            var cartItems = preloadedCartItems ?? await _cartService.GetCartItemsAsync();

            if (request.SelectedProductIds != null && request.SelectedProductIds.Any())
            {
                if (request.SelectedVariantIds != null && request.SelectedVariantIds.Length == request.SelectedProductIds.Length)
                {
                    var filtered = new List<CartItem>();
                    for (int i = 0; i < request.SelectedProductIds.Length; i++)
                    {
                        var pId = request.SelectedProductIds[i];
                        var vId = request.SelectedVariantIds[i] == 0 ? (int?)null : request.SelectedVariantIds[i];
                        var match = cartItems.FirstOrDefault(c => c.ProductId == pId && c.VariantId == vId);
                        if (match != null) filtered.Add(match);
                    }
                    cartItems = filtered;
                }
                else
                {
                    cartItems = cartItems.Where(c => request.SelectedProductIds.Contains(c.ProductId)).ToList();
                }
            }

            if (!cartItems.Any())
            {
                throw new Exception("Không có sản phẩm nào để đặt hàng.");
            }

            // Chạy toàn bộ trong transaction: đơn hàng, chi tiết, tồn kho phải cùng thành công hoặc cùng rollback
            // Dùng execution strategy vì DbContext có EnableRetryOnFailure
            var strategy = _context.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                var order = new Order
                {
                    AccountId = accountId,
                    OrderDate = DateTime.Now,
                    Status = "Pending",
                    CustomerName = request.CustomerName.Trim(),
                    CustomerPhone = request.CustomerPhone.Trim(),
                    CustomerAddress = request.CustomerAddress.Trim(),
                    Notes = request.Notes?.Trim(),
                    TotalAmount = cartItems.Sum(c => {
                        var price = c.VariantId.HasValue && c.Variant != null ? c.Variant.Price : (c.Product?.Price ?? 0m);
                        return price * c.Quantity;
                    })
                };

                await _orderRepo.AddAsync(order);
                await _orderRepo.SaveChangesAsync();

                foreach (var item in cartItems)
                {
                    decimal unitPrice = item.VariantId.HasValue && item.Variant != null ? item.Variant.Price : (item.Product?.Price ?? 0m);

                    await _orderItemRepo.AddAsync(new OrderItem
                    {
                        OrderId = order.OrderId,
                        ProductId = item.ProductId,
                        VariantId = item.VariantId,
                        Quantity = item.Quantity,
                        UnitPrice = Math.Round(unitPrice, 2)
                    });

                    // Trừ tồn kho ở MỘT nguồn duy nhất theo thứ tự ưu tiên: Variant -> Inventory -> Product
                    // (tránh trừ trùng ở nhiều bảng gây lệch tồn kho)
                    bool deducted = false;

                    if (item.VariantId.HasValue)
                    {
                        var variant = await _context.ProductVariants.FindAsync(item.VariantId.Value);
                        if (variant != null)
                        {
                            if (variant.StockQuantity < item.Quantity)
                                throw new InvalidOperationException($"Biến thể không đủ tồn kho (còn {variant.StockQuantity}).");
                            variant.StockQuantity -= item.Quantity;
                            deducted = true;
                        }
                    }

                    var inventory = await _context.Inventory.FirstOrDefaultAsync(i => i.ProductId == item.ProductId);
                    if (!deducted && inventory != null)
                    {
                        if (inventory.StockQuantity < item.Quantity)
                            throw new InvalidOperationException($"Sản phẩm không đủ tồn kho (còn {inventory.StockQuantity}).");
                        inventory.StockQuantity -= item.Quantity;
                        inventory.LastUpdated = DateTime.Now;
                        deducted = true;
                    }

                    if (!deducted)
                    {
                        var product = await _context.Products.FindAsync(item.ProductId);
                        if (product != null)
                        {
                            if (product.StockQuantity < item.Quantity)
                                throw new InvalidOperationException($"Sản phẩm không đủ tồn kho (còn {product.StockQuantity}).");
                            product.StockQuantity -= item.Quantity;
                        }
                    }

                    _context.ReceiptShipments.Add(new ReceiptShipment
                    {
                        ProductId = item.ProductId,
                        MovementType = "Shipment",
                        Quantity = item.Quantity,
                        MovementDate = DateTime.Now,
                        RelatedOrderId = order.OrderId
                    });
                }

                await _orderItemRepo.SaveChangesAsync();
                await transaction.CommitAsync();
                return order;
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }
            });
        }

        public Task<IEnumerable<Order>> GetOrderHistory(int accountId)
        {
            return GetOrderHistoryAsync(accountId);
        }

        public async Task<IEnumerable<Order>> GetOrderHistoryAsync(int accountId)
        {
            if (accountId == 0) return Enumerable.Empty<Order>();
            return await _orderRepo.GetOrdersByAccountIdAsync(accountId);
        }

        public async Task<Order?> GetOrderDetailsAsync(int orderId, int accountId)
        {
            // Use the repository method that includes OrderItems, Product, Category, Variant, Account
            var order = await _orderRepo.GetOrderWithDetailsAsync(orderId);
            if (order == null) return null;
            // Security check: ensure the order belongs to this account
            if (order.AccountId != accountId) return null;
            return order;
        }

        public Task<Order?> GetOrderDetails(int orderId, int accountId)
        {
            return GetOrderDetailsAsync(orderId, accountId);
        }

        public async Task ConfirmPaymentAsync(int orderId)
        {
            var order = await _orderRepo.GetByIdAsync(orderId);
            if (order != null)
            {
                order.Status = "Confirmed";
                _orderRepo.Update(order);
                await _orderRepo.SaveChangesAsync();
            }
        }

        public async Task RemoveOrderedItemsFromSessionCartAsync(int orderId)
        {
            await Task.CompletedTask;
        }

        public async Task<Order?> GetOrderByIdAsync(int orderId)
        {
            return await _orderRepo.GetByIdAsync(orderId);
        }

        public async Task<IEnumerable<Order>> GetOrdersByStatusAsync(string status)
        {
            return await _orderRepo.FindAsync(o => o.Status == status);
        }

        public async Task<int> GetPendingPaymentCountAsync()
        {
            var result = await _orderRepo.FindAsync(o =>
                o.Status == "Pending" ||
                o.Status == "AwaitingConfirmation");
            return result.Count();
        }

        public async Task UpdateOrderStatusAsync(int orderId, string status)
        {
            var order = await _orderRepo.GetByIdAsync(orderId);
            if (order == null) return;

            var wasCancelled = order.Status == "Cancelled";
            order.Status = status;
            _orderRepo.Update(order);
            await _orderRepo.SaveChangesAsync();

            // Hoàn kho khi đơn chuyển sang "Cancelled" (chỉ hoàn 1 lần)
            if (!wasCancelled && status == "Cancelled")
            {
                await RestoreStockForOrderAsync(orderId);
            }
        }

        /// <summary>
        /// Hoàn lại tồn kho cho các sản phẩm trong đơn hàng (dùng khi huỷ đơn).
        /// </summary>
        private async Task RestoreStockForOrderAsync(int orderId)
        {
            var orderItems = await _context.OrderItems
                .Where(oi => oi.OrderId == orderId)
                .ToListAsync();

            if (!orderItems.Any()) return;

            foreach (var item in orderItems)
            {
                if (item.VariantId.HasValue)
                {
                    var variant = await _context.ProductVariants.FindAsync(item.VariantId.Value);
                    if (variant != null) variant.StockQuantity += item.Quantity;
                }

                var inventory = await _context.Inventory.FirstOrDefaultAsync(i => i.ProductId == item.ProductId);
                if (inventory != null)
                {
                    inventory.StockQuantity += item.Quantity;
                    inventory.LastUpdated = DateTime.Now;
                }

                var product = await _context.Products.FindAsync(item.ProductId);
                if (product != null) product.StockQuantity += item.Quantity;

                // Ghi log nhập kho hoàn trả để có dấu vết
                _context.ReceiptShipments.Add(new ReceiptShipment
                {
                    ProductId = item.ProductId,
                    MovementType = "Receipt",
                    Quantity = item.Quantity,
                    MovementDate = DateTime.Now,
                    RelatedOrderId = orderId
                });
            }

            await _context.SaveChangesAsync();
        }
    }
}
