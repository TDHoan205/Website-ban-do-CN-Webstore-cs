using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Webstore.Data;
using Webstore.Data.Repositories;
using Webstore.Models;

namespace Webstore.Services
{
    public class AccountService : IAccountService
    {
        private readonly IAccountRepository _accountRepository;
        private readonly ApplicationDbContext _context;

        public AccountService(IAccountRepository accountRepository, ApplicationDbContext context)
        {
            _accountRepository = accountRepository;
            _context = context;
        }

        public async Task<Account?> GetAccountByIdAsync(int id)
        {
            return await _context.Accounts.Include(a => a.Role).FirstOrDefaultAsync(a => a.AccountId == id);
        }

        public async Task<Account?> GetAccountByUsernameAsync(string username)
        {
            return await _context.Accounts.Include(a => a.Role)
                .FirstOrDefaultAsync(a => a.Username == username);
        }

        public async Task<Account?> GetAccountByEmailAsync(string email)
        {
            if (string.IsNullOrWhiteSpace(email)) return null;
            var normalizedEmail = email.Trim().ToLowerInvariant();
            return await _context.Accounts.Include(a => a.Role)
                .FirstOrDefaultAsync(a => a.Email != null && a.Email.Trim().ToLower() == normalizedEmail);
        }

        public async Task UpdateProfileAsync(int accountId, string fullName, string? email, string phone, string? address)
        {
            var account = await _accountRepository.GetByIdAsync(accountId);
            if (account != null)
            {
                account.FullName = fullName;
                account.Email = email;
                account.Phone = phone;
                account.Address = address;

                _accountRepository.Update(account);
                await _accountRepository.SaveChangesAsync();
            }
        }

        public async Task<bool> ValidateCredentialsAsync(string usernameOrEmail, string password)
        {
            if (string.IsNullOrWhiteSpace(usernameOrEmail) || string.IsNullOrWhiteSpace(password))
                return false;

            // Try to find by username first, then by email
            var account = await GetAccountByUsernameAsync(usernameOrEmail.Trim());
            if (account == null)
            {
                account = await GetAccountByEmailAsync(usernameOrEmail);
            }

            if (account == null) return false;

            var isValid = Webstore.Models.Security.PasswordHasher.Verify(password, account.PasswordHash, out var needsRehash);
            if (isValid && needsRehash)
            {
                // Nâng cấp hash cũ (SHA256 hoặc số vòng lặp thấp) lên PBKDF2 hiện tại
                account.PasswordHash = Webstore.Models.Security.PasswordHasher.HashPassword(password);
                _accountRepository.Update(account);
                await _accountRepository.SaveChangesAsync();
            }
            return isValid;
        }

        public async Task RegisterAsync(Account account, string password)
        {
            // Normalize email to prevent duplicates
            if (!string.IsNullOrWhiteSpace(account.Email))
            {
                account.Email = account.Email.Trim().ToLowerInvariant();
            }
            
            account.PasswordHash = Webstore.Models.Security.PasswordHasher.HashPassword(password);

            if (account.RoleId == 0)
            {
                var customerRole = await _context.Roles.FirstOrDefaultAsync(r => r.RoleName == "Customer");
                if (customerRole != null)
                {
                    account.RoleId = customerRole.RoleId;
                }
                else
                {
                    throw new InvalidOperationException("Chưa có vai trò Customer trong hệ thống.");
                }
            }

            await _accountRepository.AddAsync(account);
            await _accountRepository.SaveChangesAsync();
        }

        public async Task<bool> GenerateResetTokenAsync(string email)
        {
            var account = await GetAccountByEmailAsync(email);
            if (account == null) return false;

            // Generate a secure reset token
            var resetToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            account.ResetToken = resetToken;
            account.ResetTokenExpiry = DateTime.UtcNow.AddMinutes(30);

            _accountRepository.Update(account);
            await _accountRepository.SaveChangesAsync();

            return true;
        }

        public async Task<bool> ValidateResetTokenAsync(string email, string token)
        {
            var account = await GetAccountByEmailAsync(email);
            if (account == null) return false;

            if (account.ResetToken != token) return false;
            if (account.ResetTokenExpiry == null) return false;
            if (account.ResetTokenExpiry < DateTime.UtcNow) return false;

            return true;
        }

        public async Task<bool> ResetPasswordAsync(string email, string token, string newPassword)
        {
            var account = await GetAccountByEmailAsync(email);
            if (account == null) return false;

            if (account.ResetToken != token) return false;
            if (account.ResetTokenExpiry == null) return false;
            if (account.ResetTokenExpiry < DateTime.UtcNow) return false;

            // Hash new password
            account.PasswordHash = Webstore.Models.Security.PasswordHasher.HashPassword(newPassword);

            // Clear reset token
            account.ResetToken = null;
            account.ResetTokenExpiry = null;

            _accountRepository.Update(account);
            await _accountRepository.SaveChangesAsync();

            return true;
        }
    }
}
