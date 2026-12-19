using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Security.Claims;
using Webstore.Data;
using Webstore.Infrastructure;
using Webstore.Models.AI;
using Webstore.Services.AI;

namespace Webstore.Controllers
{
    public class ChatController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IAIAgentService _aiAgent;
        private readonly ILogger<ChatController>? _logger;

        public ChatController(ApplicationDbContext context, IAIAgentService aiAgent, ILogger<ChatController>? logger = null)
        {
            _context = context;
            _aiAgent = aiAgent;
            _logger = logger;
        }

        /// <summary>
        /// Trang Chat widget (partial view)
        /// </summary>
        public IActionResult Widget()
        {
            return View();
        }

        /// <summary>
        /// Trang Chat Admin Panel
        /// </summary>
        [Route("/admin/chat")]
        public async Task<IActionResult> AdminPanel()
        {
            if (!IsAdminUser())
            {
                return RedirectToAction("Login", "Auth", new { returnUrl = "/admin/chat" });
            }

            // Get all active sessions
            var sessions = await _context.ChatSessions
                .Include(s => s.Account)
                .OrderByDescending(s => s.StartedAt)
                .ToListAsync();

            return View(sessions);
        }

        /// <summary>
        /// API: Gửi tin nhắn chat
        /// </summary>
        [HttpPost]
        [EnableRateLimiting(RateLimitingSetup.ChatPolicy)]
        public async Task<IActionResult> SendMessage([FromBody] ChatMessageRequest request)
        {
            if (string.IsNullOrWhiteSpace(request?.Message))
            {
                return Json(new { success = false, error = "Tin nhắn không được để trống" });
            }

            if (!ModelState.IsValid)
            {
                var firstError = ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).FirstOrDefault();
                return Json(new { success = false, error = firstError ?? "Tin nhắn không hợp lệ" });
            }

            try
            {
                // Chỉ tin accountId từ phiên đăng nhập (claim), KHÔNG tin accountId do client gửi lên
                var currentAccountId = GetCurrentAccountId();
                int? sessionAccountId = null;
                if (currentAccountId.HasValue &&
                    await _context.Accounts.AnyAsync(a => a.AccountId == currentAccountId.Value))
                {
                    sessionAccountId = currentAccountId;
                }

                // Get or create session
                var sessionId = request.SessionId ?? Guid.NewGuid();
                var session = await GetOrCreateSession(sessionId, sessionAccountId);

                // Save user message
                var userMessage = new ChatMessage
                {
                    SessionId = sessionId,
                    Message = request.Message,
                    SenderType = "user",
                    CreatedAt = DateTime.Now
                };
                _context.ChatMessages.Add(userMessage);

                // Determine AI Role
                string role = IsAdminUser() ? "admin" : "customer";

                // Generate AI response
                var aiResponse = await _aiAgent.ProcessMessageAsync(request.Message, role, sessionId);

                // Save AI response
                var aiMessage = new ChatMessage
                {
                    SessionId = sessionId,
                    Message = aiResponse.Message,
                    SenderType = "ai",
                    CreatedAt = DateTime.Now,
                    Metadata = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        intent = aiResponse.Intent,
                        confidence = aiResponse.Confidence,
                        shouldEscalate = aiResponse.ShouldEscalate,
                        products = aiResponse.Products
                    })
                };
                _context.ChatMessages.Add(aiMessage);

                // Log for AI evaluation
                _context.AIConversationLogs.Add(new AIConversationLog
                {
                    SessionId = sessionId,
                    UserMessage = request.Message,
                    AIResponse = aiResponse.Message,
                    IntentDetected = aiResponse.Intent,
                    ConfidenceScore = aiResponse.Confidence,
                    WasEscalated = aiResponse.ShouldEscalate,
                    CreatedAt = DateTime.Now
                });

                await _context.SaveChangesAsync();

                return Json(new
                {
                    success = true,
                    sessionId = sessionId,
                    userMessageId = userMessage.MessageId,
                    aiMessageId = aiMessage.MessageId,
                    message = aiResponse.Message,
                    intent = aiResponse.Intent,
                    products = aiResponse.Products,
                    timestamp = DateTime.Now
                });
            }
            catch (Microsoft.EntityFrameworkCore.DbUpdateException dbEx)
            {
                // Log the inner exception for debugging
                var innerMessage = dbEx.InnerException?.Message ?? dbEx.Message;
                _logger?.LogError(dbEx, "Database error in SendMessage: {InnerMessage}", innerMessage);
                return Json(new { success = false, error = "Lỗi khi lưu dữ liệu: " + innerMessage });
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error in SendMessage");
                return Json(new { success = false, error = "Có lỗi xảy ra: " + ex.Message });
            }
        }

        /// <summary>
        /// API: Lấy lịch sử chat
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetHistory(Guid sessionId)
        {
            if (!await CanAccessSessionAsync(sessionId))
            {
                return Json(new { success = false, error = "Bạn không có quyền truy cập phiên chat này." });
            }

            var messages = await _context.ChatMessages
                .Where(m => m.SessionId == sessionId)
                .OrderBy(m => m.CreatedAt)
                .Select(m => new
                {
                    messageId = m.MessageId,
                    senderType = m.SenderType,
                    message = m.Message,
                    createdAt = m.CreatedAt,
                    metadata = m.Metadata
                })
                .ToListAsync();

            return Json(new { success = true, messages });
        }

        /// <summary>
        /// API: Yêu cầu gặp Admin
        /// </summary>
        [HttpPost]
        [EnableRateLimiting(RateLimitingSetup.ChatPolicy)]
        public async Task<IActionResult> Escalate([FromBody] EscalateRequest request)
        {
            if (request.SessionId == Guid.Empty)
            {
                return Json(new { success = false, error = "Session không hợp lệ" });
            }

            if (!await CanAccessSessionAsync(request.SessionId))
            {
                return Json(new { success = false, error = "Bạn không có quyền truy cập phiên chat này." });
            }

            var session = await _context.ChatSessions
                .Include(s => s.Account)
                .FirstOrDefaultAsync(s => s.SessionId == request.SessionId);
            if (session == null)
            {
                return Json(new { success = false, error = "Session không tìm thấy" });
            }

            // Update session status
            session.Status = "escalated";

            // Create notification for admins
            var admins = await _context.Accounts
                .Include(a => a.Role)
                .Where(a => a.Role != null && (a.Role.RoleName == "Admin" || a.Role.RoleName == "admin"))
                .ToListAsync();

            foreach (var admin in admins)
            {
                var notification = new Notification
                {
                    AccountId = admin.AccountId,
                    Type = "chat_escalated",
                    Message = $"Khách hàng {session.Account?.FullName ?? "Ẩn danh"} cần hỗ trợ qua chat",
                    Link = "/admin/chat",
                    IsRead = false,
                    CreatedAt = DateTime.Now
                };
                _context.Notifications.Add(notification);
            }

            // Add system message
            var systemMessage = new ChatMessage
            {
                SessionId = request.SessionId,
                Message = "Yêu cầu của bạn đã được chuyển đến quản trị viên. Vui lòng chờ trong giây lát.",
                SenderType = "system",
                CreatedAt = DateTime.Now
            };
            _context.ChatMessages.Add(systemMessage);

            await _context.SaveChangesAsync();

            return Json(new { success = true, message = "Đã chuyển yêu cầu đến quản trị viên" });
        }

        /// <summary>
        /// API: Admin nhận chat
        /// </summary>
        [HttpPost]
        [Route("/api/admin/chat/accept")]
        public async Task<IActionResult> AcceptChat([FromBody] AcceptChatRequest? request, Guid? sessionId = null)
        {
            if (!IsAdminUser())
            {
                return Json(new { success = false, error = "Bạn không có quyền truy cập" });
            }

            var targetSessionId = request?.SessionId ?? sessionId ?? Guid.Empty;
            if (targetSessionId == Guid.Empty)
            {
                return Json(new { success = false, error = "Session không hợp lệ" });
            }

            var session = await _context.ChatSessions.FindAsync(targetSessionId);
            if (session == null)
            {
                return Json(new { success = false, error = "Session không tìm thấy" });
            }

            var adminId = GetCurrentAccountId();
            if (!adminId.HasValue)
            {
                return Json(new { success = false, error = "Không xác định được admin" });
            }

            session.AssignedTo = adminId.Value;
            session.Status = "active";

            // Add welcome message from admin
            var welcomeMessage = new ChatMessage
            {
                SessionId = targetSessionId,
                Message = "Xin chào! Mình là quản trị viên TechStore. Mình có thể giúp gì cho bạn?",
                SenderType = "admin",
                CreatedAt = DateTime.Now
            };
            _context.ChatMessages.Add(welcomeMessage);

            await _context.SaveChangesAsync();

            return Json(new { success = true });
        }

        /// <summary>
        /// API: Admin gửi tin nhắn
        /// </summary>
        [HttpPost]
        [Route("/api/admin/chat/reply")]
        public async Task<IActionResult> AdminReply([FromBody] AdminReplyRequest request)
        {
            if (!IsAdminUser())
            {
                return Json(new { success = false, error = "Bạn không có quyền truy cập" });
            }

            if (string.IsNullOrWhiteSpace(request?.Message) || request.SessionId == Guid.Empty)
            {
                return Json(new { success = false, error = "Dữ liệu không hợp lệ" });
            }

            var adminId = GetCurrentAccountId();
            if (!adminId.HasValue)
            {
                return Json(new { success = false, error = "Không xác định được admin" });
            }

            var session = await _context.ChatSessions.FindAsync(request.SessionId);
            if (session == null)
            {
                return Json(new { success = false, error = "Session không tìm thấy" });
            }

            // Save admin message
            var adminMessage = new ChatMessage
            {
                SessionId = request.SessionId,
                Message = request.Message,
                SenderType = "admin",
                CreatedAt = DateTime.Now
            };
            _context.ChatMessages.Add(adminMessage);

            // Notify customer if logged in
            if (session.AccountId.HasValue)
            {
                var notification = new Notification
                {
                    AccountId = session.AccountId.Value,
                    Type = "chat_message",
                    Message = "Quản trị viên đã trả lời tin nhắn của bạn",
                    Link = "/chat",
                    IsRead = false,
                    CreatedAt = DateTime.Now
                };
                _context.Notifications.Add(notification);
            }

            await _context.SaveChangesAsync();

            return Json(new { success = true });
        }

        /// <summary>
        /// API: Kết thúc chat
        /// </summary>
        [HttpPost]
        [Route("/api/admin/chat/end")]
        public async Task<IActionResult> EndChat(Guid sessionId)
        {
            if (!IsAdminUser())
            {
                return Json(new { success = false, error = "Bạn không có quyền truy cập" });
            }

            var session = await _context.ChatSessions.FindAsync(sessionId);
            if (session == null)
            {
                return Json(new { success = false, error = "Session không tìm thấy" });
            }

            session.Status = "closed";
            session.EndedAt = DateTime.Now;

            // Add goodbye message
            var goodbyeMessage = new ChatMessage
            {
                SessionId = sessionId,
                Message = "Cảm ơn bạn đã chat với TechStore! Nếu cần hỗ trợ, hãy liên hệ lại nhé.",
                SenderType = "system",
                CreatedAt = DateTime.Now
            };
            _context.ChatMessages.Add(goodbyeMessage);

            await _context.SaveChangesAsync();

            return Json(new { success = true });
        }

        /// <summary>
        /// API: Lấy tin nhắn mới (polling)
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetNewMessages(Guid sessionId, int? lastMessageId)
        {
            if (!await CanAccessSessionAsync(sessionId))
            {
                return Json(new { success = false, error = "Bạn không có quyền truy cập phiên chat này." });
            }

            var query = _context.ChatMessages
                .Where(m => m.SessionId == sessionId);

            if (lastMessageId.HasValue)
            {
                query = query.Where(m => m.MessageId > lastMessageId.Value);
            }

            var messages = await query
                .OrderBy(m => m.CreatedAt)
                .Select(m => new
                {
                    messageId = m.MessageId,
                    senderType = m.SenderType,
                    message = m.Message,
                    createdAt = m.CreatedAt
                })
                .ToListAsync();

            var session = await _context.ChatSessions.FindAsync(sessionId);
            return Json(new { success = true, messages, status = session?.Status ?? "active" });
        }

        /// <summary>
        /// API: Danh sách phiên chat cho Admin
        /// </summary>
        [HttpGet]
        [Route("/api/admin/chat/sessions")]
        public async Task<IActionResult> AdminSessions()
        {
            if (!IsAdminUser())
            {
                return Json(new { success = false, error = "Bạn không có quyền truy cập" });
            }

            var sessions = await _context.ChatSessions
                .Include(s => s.Account)
                .OrderByDescending(s => s.StartedAt)
                .Select(s => new
                {
                    sessionId = s.SessionId,
                    accountId = s.AccountId,
                    accountName = s.Account != null ? s.Account.FullName : "Khách vãng lai",
                    username = s.Account != null ? s.Account.Username : "guest",
                    status = s.Status,
                    assignedTo = s.AssignedTo,
                    startedAt = s.StartedAt,
                    endedAt = s.EndedAt,
                    lastMessageAt = _context.ChatMessages
                        .Where(m => m.SessionId == s.SessionId)
                        .OrderByDescending(m => m.CreatedAt)
                        .Select(m => (DateTime?)m.CreatedAt)
                        .FirstOrDefault()
                })
                .ToListAsync();

            return Json(new { success = true, sessions });
        }

        /// <summary>
        /// API: Lấy lịch sử chat cho Admin theo session
        /// </summary>
        [HttpGet]
        [Route("/api/admin/chat/history")]
        public async Task<IActionResult> AdminHistory(Guid sessionId, int? lastMessageId)
        {
            if (!IsAdminUser())
            {
                return Json(new { success = false, error = "Bạn không có quyền truy cập" });
            }

            var query = _context.ChatMessages.Where(m => m.SessionId == sessionId);
            if (lastMessageId.HasValue)
            {
                query = query.Where(m => m.MessageId > lastMessageId.Value);
            }

            var messages = await query
                .OrderBy(m => m.CreatedAt)
                .Select(m => new
                {
                    messageId = m.MessageId,
                    senderType = m.SenderType,
                    message = m.Message,
                    createdAt = m.CreatedAt
                })
                .ToListAsync();

            return Json(new { success = true, messages });
        }

        /// <summary>
        /// Get or create chat session
        /// </summary>
        private async Task<ChatSession> GetOrCreateSession(Guid sessionId, int? accountId)
        {
            var session = await _context.ChatSessions.FindAsync(sessionId);

            if (session == null)
            {
                session = new ChatSession
                {
                    SessionId = sessionId,
                    AccountId = accountId,
                    Status = "active",
                    StartedAt = DateTime.Now
                };
                _context.ChatSessions.Add(session);
                await _context.SaveChangesAsync();
            }
            else if (session.AccountId == null && accountId.HasValue)
            {
                // Chỉ gán account cho phiên guest khi account thực sự tồn tại
                var accountExists = await _context.Accounts.AnyAsync(a => a.AccountId == accountId.Value);
                if (accountExists)
                {
                    session.AccountId = accountId;
                    await _context.SaveChangesAsync();
                }
            }

            return session;
        }

        private int? GetCurrentAccountId()
        {
            var claimValue = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (int.TryParse(claimValue, out var accountId))
            {
                return accountId;
            }

            return HttpContext.Session.GetInt32("AccountId");
        }

        /// <summary>
        /// Kiểm tra quyền truy cập một phiên chat: admin, chủ phiên, hoặc phiên ẩn danh (guest).
        /// </summary>
        private async Task<bool> CanAccessSessionAsync(Guid sessionId)
        {
            if (IsAdminUser()) return true;

            var session = await _context.ChatSessions.FindAsync(sessionId);
            if (session == null) return false;
            if (session.AccountId == null) return true; // phiên guest - chỉ ai có GUID mới biết

            var currentAccountId = GetCurrentAccountId();
            return currentAccountId.HasValue && currentAccountId.Value == session.AccountId.Value;
        }

        private bool IsAdminUser()
        {
            return User.IsInRole("Admin") ||
                   User.IsInRole("admin") ||
                   User.IsInRole("Employee") ||
                   User.IsInRole("employee");
        }
    }

    // Request/Response DTOs
    public class ChatMessageRequest
    {
        public Guid? SessionId { get; set; }
        public string Message { get; set; } = "";
        public int? AccountId { get; set; }
    }

    public class EscalateRequest
    {
        public Guid SessionId { get; set; }
        public string? Reason { get; set; }
    }

    public class AdminReplyRequest
    {
        public Guid SessionId { get; set; }
        public string Message { get; set; } = "";
    }

    public class AcceptChatRequest
    {
        public Guid SessionId { get; set; }
    }
}
