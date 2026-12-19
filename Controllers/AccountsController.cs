using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Webstore.Data;
using Webstore.Models;

namespace Webstore.Controllers
{
    [Authorize(Roles = "Admin")]
    public class AccountsController : Controller
    {
        private readonly ApplicationDbContext _context;

        public AccountsController(ApplicationDbContext context)
        {
            _context = context;
        }

        // GET: /Accounts
        public IActionResult Index(string? search, string? sortOrder, int pageNumber = 1, int pageSize = 10)
        {
            var query = _context.Accounts.Include(a => a.Role).AsQueryable();
            if (!string.IsNullOrWhiteSpace(search))
            {
                query = query.Where(a => a.Username.Contains(search)
                                       || (a.FullName != null && a.FullName.Contains(search))
                                       || (a.Email != null && a.Email.Contains(search)));
            }

            ViewBag.UsernameSortParm = sortOrder == "username" ? "username_desc" : "username";
            ViewBag.FullNameSortParm = sortOrder == "fullname" ? "fullname_desc" : "fullname";
            ViewBag.EmailSortParm = sortOrder == "email" ? "email_desc" : "email";
            ViewBag.RoleSortParm = sortOrder == "role" ? "role_desc" : "role";

            query = sortOrder switch
            {
                "username" => query.OrderBy(a => a.Username),
                "username_desc" => query.OrderByDescending(a => a.Username),
                "fullname" => query.OrderBy(a => a.FullName),
                "fullname_desc" => query.OrderByDescending(a => a.FullName),
                "email" => query.OrderBy(a => a.Email),
                "email_desc" => query.OrderByDescending(a => a.Email),
                "role" => query.OrderBy(a => a.Role != null ? a.Role.RoleName : string.Empty),
                "role_desc" => query.OrderByDescending(a => a.Role != null ? a.Role.RoleName : string.Empty),
                _ => query.OrderBy(a => a.Username)
            };

            var accounts = PagedList<Account>.Create(query, pageNumber, pageSize);
            ViewBag.Search = search;
            ViewBag.SortOrder = sortOrder;
            ViewBag.PageSize = pageSize;
            return View(accounts);
        }

        // GET: /Accounts/Create
        public IActionResult Create()
        {
            ViewBag.Roles = _context.Roles.OrderBy(r => r.RoleName).ToList();
            return View();
        }

        // POST: /Accounts/Create
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create([Bind("Username,Email,FullName,Phone,Address,RoleId")] Account account, string password, bool isActive = true)
        {
            ViewBag.Roles = await _context.Roles.OrderBy(r => r.RoleName).ToListAsync();
            if (!ModelState.IsValid)
            {
                return View(account);
            }

            if (string.IsNullOrWhiteSpace(password) || password.Length < 6)
            {
                ModelState.AddModelError("password", "Mật khẩu phải có ít nhất 6 ký tự");
                return View(account);
            }

            var roleExists = await _context.Roles.AnyAsync(r => r.RoleId == account.RoleId);
            if (!roleExists)
            {
                ModelState.AddModelError("RoleId", "Vai trò không hợp lệ");
                return View(account);
            }

            var usernameExists = await _context.Accounts.AnyAsync(a => a.Username == account.Username);
            if (usernameExists)
            {
                ModelState.AddModelError("Username", "Tên đăng nhập đã tồn tại");
                return View(account);
            }

            account.PasswordHash = Webstore.Models.Security.PasswordHasher.HashPassword(password);
            if (account.IsActive == null) account.IsActive = isActive;
            _context.Add(account);
            await _context.SaveChangesAsync();
            TempData["Success"] = "Tạo tài khoản thành công";
            return RedirectToAction(nameof(Index));
        }

        // GET: /Accounts/Edit/5
        public async Task<IActionResult> Edit(int? id)
        {
            if (id == null) return NotFound();

            var account = await _context.Accounts.FindAsync(id);
            if (account == null) return NotFound();

            ViewBag.Roles = await _context.Roles.OrderBy(r => r.RoleName).ToListAsync();
            return View(account);
        }

        // POST: /Accounts/Edit/5
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, [Bind("AccountId,Username,Email,FullName,Phone,Address,RoleId,IsActive")] Account account, string? newPassword)
        {
            if (id != account.AccountId) return NotFound();

            ViewBag.Roles = await _context.Roles.OrderBy(r => r.RoleName).ToListAsync();

            if (!ModelState.IsValid)
            {
                return View(account);
            }

            var roleExists = await _context.Roles.AnyAsync(r => r.RoleId == account.RoleId);
            if (!roleExists)
            {
                ModelState.AddModelError("RoleId", "Vai trò không hợp lệ");
                return View(account);
            }

            var usernameExists = await _context.Accounts.AnyAsync(a => a.Username == account.Username && a.AccountId != account.AccountId);
            if (usernameExists)
            {
                ModelState.AddModelError("Username", "Tên đăng nhập đã tồn tại");
                return View(account);
            }

            if (!string.IsNullOrWhiteSpace(newPassword) && newPassword.Length < 6)
            {
                ModelState.AddModelError("newPassword", "Mật khẩu mới phải có ít nhất 6 ký tự");
                return View(account);
            }

            try
            {
                var existing = await _context.Accounts.FindAsync(id);
                if (existing == null) return NotFound();

                existing.Username = account.Username;
                existing.Email = account.Email;
                existing.FullName = account.FullName;
                existing.Phone = account.Phone;
                existing.Address = account.Address;
                existing.RoleId = account.RoleId;
                existing.IsActive = account.IsActive;

                if (!string.IsNullOrWhiteSpace(newPassword))
                {
                    existing.PasswordHash = Webstore.Models.Security.PasswordHasher.HashPassword(newPassword);
                }

                await _context.SaveChangesAsync();
                TempData["Success"] = "Cập nhật tài khoản thành công";
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!await _context.Accounts.AnyAsync(e => e.AccountId == id))
                {
                    return NotFound();
                }
                else
                {
                    throw;
                }
            }
            return RedirectToAction(nameof(Index));
        }

        // GET: /Accounts/Delete/5
        public async Task<IActionResult> Delete(int? id)
        {
            if (id == null) return NotFound();

            var account = await _context.Accounts.FirstOrDefaultAsync(a => a.AccountId == id);
            if (account == null) return NotFound();

            return View(account);
        }

        // POST: /Accounts/Delete/5
        [HttpPost, ActionName("Delete")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            var account = await _context.Accounts.FindAsync(id);
            if (account == null) return NotFound();

            _context.Accounts.Remove(account);
            await _context.SaveChangesAsync();
            TempData["Success"] = "Xóa tài khoản thành công";
            return RedirectToAction(nameof(Index));
        }
    }
}

