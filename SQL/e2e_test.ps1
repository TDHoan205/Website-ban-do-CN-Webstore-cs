# K?ch b?n test end-to-end cho Webstore (ASP.NET Core MVC)
# Ch?y khi app dang ? http://localhost:5000:  powershell -File SQL\e2e_test.ps1
$ErrorActionPreference = "Stop"
$base = "http://localhost:5000"

$script:pass = 0; $script:fail = 0; $script:failList = @()

function Check($name, $cond, $detail = "") {
    if ($cond) { $script:pass++; Write-Host "  [PASS] $name" -ForegroundColor Green }
    else { $script:fail++; $script:failList += $name; Write-Host "  [FAIL] $name  $detail" -ForegroundColor Red }
}
function Get-Token($content) {
    $m = [regex]::Match($content, 'name="__RequestVerificationToken"[^>]*value="([^"]+)"')
    if (-not $m.Success) { $m = [regex]::Match($content, 'value="([^"]+)"[^>]*name="__RequestVerificationToken"') }
    return $m.Groups[1].Value
}
function Get-Page($url, $session) {
    try {
        $r = Invoke-WebRequest -Uri $url -UseBasicParsing -MaximumRedirection 5 -WebSession $session -TimeoutSec 20
        return $r
    } catch { return $_.Exception.Response }
}
function Get-Status($url, $session) {
    # Di theo redirect; tra ve ma HTTP cuoi cung
    try {
        $r = Invoke-WebRequest -Uri $url -UseBasicParsing -WebSession $session -TimeoutSec 20
        return [int]$r.StatusCode
    } catch {
        if ($_.Exception.Response) { return [int]$_.Exception.Response.StatusCode } else { return 0 }
    }
}
function Get-FinalUrl($url, $session) {
    # Di theo redirect va tra ve URL cuoi cung (PowerShell 5.1 khong lo Location header khi chan redirect)
    try {
        $r = Invoke-WebRequest -Uri $url -UseBasicParsing -WebSession $session -TimeoutSec 20
        # PowerShell 5.1: BaseResponse.ResponseUri la URL cuoi sau redirect
        return $r.BaseResponse.ResponseUri.AbsoluteUri
    } catch {
        if ($_.Exception.Response) { return $_.Exception.Response.ResponseUri.AbsoluteUri } else { return "" }
    }
}
function Post-NoThrow($url, $session, $body, $headers) {
    try {
        $invokeArgs = @{ Uri = $url; Method = "Post"; UseBasicParsing = $true; WebSession = $session; Body = $body; TimeoutSec = 20 }
        if ($headers) { $invokeArgs.Headers = $headers }
        return Invoke-WebRequest @invokeArgs
    } catch {
        $resp = $_.Exception.Response
        if ($resp) {
            $sr = New-Object System.IO.StreamReader($resp.GetResponseStream())
            return [pscustomobject]@{ StatusCode = [int]$resp.StatusCode; Content = $sr.ReadToEnd() }
        }
        return [pscustomobject]@{ StatusCode = 0; Content = $_.Exception.Message }
    }
}
function New-Session { return New-Object Microsoft.PowerShell.Commands.WebRequestSession }
function Get-TokenField($url, $session) {
    $page = Invoke-WebRequest -Uri $url -UseBasicParsing -WebSession $session
    return Get-Token $page.Content
}
function Post-Form($url, $session, $fields, $token) {
    # Gui form-urlencoded voi token trong body (on dinh hon header tren PowerShell 5.1)
    $pairs = @()
    foreach ($k in $fields.Keys) { $pairs += "$k=$([uri]::EscapeDataString([string]$fields[$k]))" }
    if ($token) { $pairs += "__RequestVerificationToken=$([uri]::EscapeDataString($token))" }
    return Post-NoThrow $url $session ($pairs -join "&") @{ "Content-Type" = "application/x-www-form-urlencoded" }
}
function Login($s, $user, $pass) {
    $tok = Get-TokenField "$base/Auth/Login" $s
    return Invoke-WebRequest -Uri "$base/Auth/Login" -Method Post -UseBasicParsing -WebSession $s -MaximumRedirection 5 `
        -Body @{ username = $user; password = $pass; __RequestVerificationToken = $tok }
}

Write-Host "`n=== 0. Server dang chay ===" -ForegroundColor Cyan
$anon = New-Session
Check "GET / tra ve 200" ((Get-Status "$base/" $anon) -eq 200)

Write-Host "`n=== 1. Cac trang cong khai (GET) ===" -ForegroundColor Cyan
$publicPages = @(
    "/", "/Shop/Products", "/Shop/Products?search=nokia&sortBy=price_asc&page=1",
    "/Shop/Cart", "/Shop/Support", "/Auth/Login", "/Auth/Register", "/Auth/ForgotPassword",
    "/Shop/GetCartCount", "/Shop/GetFeaturedProductsPartial", "/Shop/GetHotProductsPartial"
)
foreach ($p in $publicPages) { Check "GET $p = 200" ((Get-Status "$base$p" $anon) -eq 200) }

$homeHtml = (Invoke-WebRequest -Uri "$base/Shop/Products" -UseBasicParsing -WebSession $anon).Content
# Chon san pham con hang truc tiep tu DB (tranh het ton kho sau nhieu lan test)
$productId = 0
$row = sqlcmd -S localhost -d TechShopWebsite1 -h -1 -W -Q "SET NOCOUNT ON; SELECT TOP 1 product_id FROM Inventory WHERE quantity_in_stock >= 5 ORDER BY product_id DESC"
if ($row) { $productId = [int](($row | Select-Object -First 1).ToString().Trim()) }
Check "Tim duoc san pham con hang trong DB (id=$productId)" ($productId -gt 0)
Check "GET /Shop/Product/$productId = 200" ((Get-Status "$base/Shop/Product/$productId" $anon) -eq 200)

Write-Host "`n=== 2. Bao mat: chua dang nhap ===" -ForegroundColor Cyan
foreach ($adminUrl in @("/Dashboard", "/Orders", "/Products", "/Accounts", "/Categories", "/Suppliers", "/Inventory", "/Seed", "/CartItems", "/OrderItems", "/ReceiptShipments")) {
    $final = Get-FinalUrl "$base$adminUrl" $anon
    Check "Admin area $adminUrl bi chan (chuyen ve Login)" ($final -match '/Auth/Login') "url cuoi: $final"
}
$homeTok = Get-Token $homeHtml
$r = Invoke-WebRequest -Uri "$base/Shop/AddToCart" -Method Post -UseBasicParsing -WebSession $anon -Headers @{ "RequestVerificationToken" = $homeTok; "X-Requested-With" = "XMLHttpRequest" } -Body @{ productId = $productId; quantity = 1 }
Check "AddToCart khi chua dang nhap -> requireLogin" ($r.Content -match '"requireLogin":true')
$r = Invoke-WebRequest -Uri "$base/Shop/PlaceOrder" -Method Post -UseBasicParsing -WebSession $anon -ContentType "application/json" -Headers @{ "RequestVerificationToken" = $homeTok } -Body (@{ CustomerName = "A"; CustomerPhone = "0901234567"; CustomerAddress = "123 ABC XYZ"; PaymentMethod = "qr" } | ConvertTo-Json)
Check "PlaceOrder khi chua dang nhap -> requireLogin" ($r.Content -match '"requireLogin":true')
Check "Endpoint /api/reset-data da bi xoa (404)" ((Get-Status "$base/api/reset-data" $anon) -eq 404)

Write-Host "`n=== 3. CSRF: POST thieu token ===" -ForegroundColor Cyan
$csrf = New-Object Microsoft.PowerShell.Commands.WebRequestSession
$r = Post-NoThrow "$base/Auth/Login" $csrf @{ username = "khachhang1"; password = "password123" } $null
Check "Login khong token bi tu choi (400)" ($r.StatusCode -eq 400) "nhan $($r.StatusCode)"

Write-Host "`n=== 4. Dang nhap khach hang ===" -ForegroundColor Cyan
$cust = New-Session
$r = Login $cust "khachhang1" "password123"
Check "Dang nhap khachhang1 thanh cong" ($r.Content -match 'khachhang1')
$r = Login (New-Session) "khachhang1" "sai_mat_khau"
Check "Dang nhap sai mat khau bi tu choi" (-not ($r.Content -match 'user-dropdown'))
$r = Login (New-Session) "khong_ton_tai" "password123"
Check "Dang nhap tai khoan khong ton tai bi tu choi" (-not ($r.Content -match 'user-dropdown'))

Write-Host "`n=== 5. Gio hang (khach hang) ===" -ForegroundColor Cyan
$r = Invoke-WebRequest -Uri "$base/" -UseBasicParsing -WebSession $cust
$tok = Get-Token $r.Content
$r = Invoke-WebRequest -Uri "$base/Shop/AddToCart" -Method Post -UseBasicParsing -WebSession $cust -Headers @{ "RequestVerificationToken" = $tok; "X-Requested-With" = "XMLHttpRequest" } -Body @{ productId = $productId; quantity = 1 }
Check "Them san pham vao gio" ($r.Content -match '"success":true')
$r = Invoke-WebRequest -Uri "$base/Shop/GetCartCount" -UseBasicParsing -WebSession $cust
Check "Dem gio hang >= 1" ([int]$r.Content -ge 1)
$r = Invoke-WebRequest -Uri "$base/Shop/UpdateCart" -Method Post -UseBasicParsing -WebSession $cust -Headers @{ "RequestVerificationToken" = $tok; "X-Requested-With" = "XMLHttpRequest" } -Body @{ productId = $productId; quantity = 2 }
Check "Cap nhat so luong trong gio" ($r.Content -match '"success":true')
$r = Invoke-WebRequest -Uri "$base/Shop/UpdateCart" -Method Post -UseBasicParsing -WebSession $cust -Headers @{ "RequestVerificationToken" = $tok; "X-Requested-With" = "XMLHttpRequest" } -Body @{ productId = $productId; quantity = 99999 }
Check "Cap nhat vuot ton kho bi chan" ($r.Content -match '"success":false') "response: $($r.Content)"
$r = Invoke-WebRequest -Uri "$base/Shop/RemoveFromCart" -Method Post -UseBasicParsing -WebSession $cust -Headers @{ "RequestVerificationToken" = $tok; "X-Requested-With" = "XMLHttpRequest" } -Body @{ productId = $productId }
Check "Xoa san pham khoi gio" ($r.Content -match '"success":true')
Check "GET /Shop/Checkout khi gio trong -> redirect ve Cart" ((Get-FinalUrl "$base/Shop/Checkout" $cust) -match '/Shop/Cart')

Write-Host "`n=== 6. Dat hang (khach hang) ===" -ForegroundColor Cyan
$r = Invoke-WebRequest -Uri "$base/Shop/AddToCart" -Method Post -UseBasicParsing -WebSession $cust -Headers @{ "RequestVerificationToken" = $tok; "X-Requested-With" = "XMLHttpRequest" } -Body @{ productId = $productId; quantity = 1 }
Check "Them lai san pham de dat hang" ($r.Content -match '"success":true')
$r = Invoke-WebRequest -Uri "$base/Shop/Checkout" -UseBasicParsing -WebSession $cust
Check "GET /Shop/Checkout = 200 khi co hang" ($r.StatusCode -eq 200)
$tok = Get-Token $r.Content
$bad = @{ CustomerName = "A"; CustomerPhone = "123"; CustomerAddress = "ngan"; PaymentMethod = "qr" } | ConvertTo-Json
$r = Post-NoThrow "$base/Shop/PlaceOrder" $cust $bad @{ "RequestVerificationToken" = $tok; "Content-Type" = "application/json" }
Check "PlaceOrder voi du lieu sai -> success=false" ($r.Content -match '"success":false') "response: $($r.Content)"
$good = @{ CustomerName = "Le Minh Cuong"; CustomerPhone = "0901234567"; CustomerAddress = "789 Duong DEF, Quan 3, TP.HCM"; Notes = "Test E2E"; PaymentMethod = "qr" } | ConvertTo-Json
$r = Post-NoThrow "$base/Shop/PlaceOrder" $cust $good @{ "RequestVerificationToken" = $tok; "Content-Type" = "application/json" }
$orderId = if ($r.Content -match '"orderId":(\d+)') { [int]$Matches[1] } else { 0 }
Check "PlaceOrder hop le -> success=true (orderId=$orderId)" ($r.Content -match '"success":true') "response: $($r.Content)"
Check "Gio hang duoc xoa sau khi dat" ([int](Invoke-WebRequest -Uri "$base/Shop/GetCartCount" -UseBasicParsing -WebSession $cust).Content -eq 0)
Check "GET /Shop/OrderHistory = 200" ((Get-Status "$base/Shop/OrderHistory" $cust) -eq 200)
Check "Don hang moi xuat hien trong lich su" ((Invoke-WebRequest -Uri "$base/Shop/OrderHistory" -UseBasicParsing -WebSession $cust).Content -match "#?$orderId")
$od = Get-Page "$base/Shop/OrderDetail/$orderId" $cust
Check "GET /Shop/OrderDetail/$orderId = 200" ($od.StatusCode -eq 200)
$r = Post-Form "$base/Shop/ConfirmPayment" $cust @{ orderId = $orderId } $tok
Check "Xac nhan chuyen khoan -> AwaitingConfirmation" ($r.Content -match '"success":true') "response: $($r.Content)"

Write-Host "`n=== 7. Ho so ca nhan ===" -ForegroundColor Cyan
Check "GET /Shop/Profile = 200" ((Get-Status "$base/Shop/Profile" $cust) -eq 200)
$r = Post-Form "$base/Shop/UpdateProfile" $cust @{ fullName = "Le Minh Cuong"; email = "cuong.le@email.com"; phone = "0901234567"; address = "789 Duong DEF, Quan 3" } $tok
Check "UpdateProfile (form + token, dung nhu trang Profile) -> success=true" ($r.Content -match '"success":true') "response: $($r.Content)"
$r = Post-Form "$base/Shop/UpdateProfile" $cust @{ fullName = "Le Minh Cuong"; email = "saiemail"; phone = "0901234567"; address = "789 Duong DEF" } $tok
Check "UpdateProfile voi email sai bi tu choi" ($r.Content -match '"success":false') "response: $($r.Content)"
$r = Post-Form "$base/Shop/UpdateProfile" $cust @{ fullName = ""; email = "cuong.le@email.com"; phone = "0901234567"; address = "789 Duong DEF" } $tok
Check "UpdateProfile thieu ho ten bi tu choi" ($r.Content -match '"success":false') "response: $($r.Content)"

Write-Host "`n=== 8. Admin ===" -ForegroundColor Cyan
$admin = New-Session
$r = Login $admin "admin" "admin123"
Check "Dang nhap admin thanh cong" ($r.Content -match 'admin')
foreach ($u in @("/Dashboard", "/Orders", "/Products", "/Accounts", "/Categories", "/Suppliers", "/Inventory", "/CartItems", "/OrderItems", "/ReceiptShipments")) {
    Check "Admin GET $u = 200" ((Get-Status "$base$u" $admin) -eq 200)
}
$r = Invoke-WebRequest -Uri "$base/Orders/Manage/$orderId" -UseBasicParsing -WebSession $admin
Check "Admin xem chi tiet don $orderId = 200" ($r.StatusCode -eq 200)
$atok = Get-Token $r.Content
$r = Invoke-WebRequest -Uri "$base/Orders/ConfirmPayment" -Method Post -UseBasicParsing -WebSession $admin -MaximumRedirection 5 -Headers @{ "RequestVerificationToken" = $atok } -Body @{ orderId = $orderId }
Check "Admin xac nhan thanh toan don $orderId" ($r.Content -match 'Processing|preparing|Manage')
$r = Post-NoThrow "$base/Orders/UpdateStatus" $admin @{ orderId = $orderId; status = "Shipped" } @{ "RequestVerificationToken" = $atok; "X-Requested-With" = "XMLHttpRequest" }
Check "Admin doi trang thai -> Shipped" ($r.Content -match '"success":true') "response: $($r.Content)"
$r = Post-NoThrow "$base/Orders/UpdateStatus" $admin @{ orderId = $orderId; status = "TrangThaiBia" } @{ "RequestVerificationToken" = $atok; "X-Requested-With" = "XMLHttpRequest" }
Check "Admin doi trang thai khong hop le bi chan" ($r.Content -match '"success":false') "response: $($r.Content)"

Write-Host "`n=== 9. Dang ky tai khoan moi ===" -ForegroundColor Cyan
$newUser = "testuser_" + (Get-Random -Maximum 99999)
$reg = New-Session
$page = Invoke-WebRequest -Uri "$base/Auth/Register" -UseBasicParsing -WebSession $reg
$rtok = Get-Token $page.Content
$r = Invoke-WebRequest -Uri "$base/Auth/Register" -Method Post -UseBasicParsing -WebSession $reg -MaximumRedirection 5 -Body @{ Username = $newUser; password = "test123456"; FullName = "Test User"; Email = "$newUser@test.com"; Phone = "0912345678"; Address = "1 Test Street"; __RequestVerificationToken = $rtok }
Check "Dang ky $newUser thanh cong (chuyen ve trang Login)" ((Get-FinalUrl "$base/Auth/Login" $reg) -match '/Auth/Login')
$r = Login (New-Session) $newUser "test123456"
Check "Dang nhap bang tai khoan moi" ($r.Content -match $newUser)

Write-Host "`n=== 10. Dang xuat ===" -ForegroundColor Cyan
$r = Invoke-WebRequest -Uri "$base/" -UseBasicParsing -WebSession $cust
$ltok = Get-Token $r.Content
$r = Invoke-WebRequest -Uri "$base/Auth/Logout" -Method Post -UseBasicParsing -WebSession $cust -MaximumRedirection 5 -Body @{ __RequestVerificationToken = $ltok }
$after = Invoke-WebRequest -Uri "$base/" -UseBasicParsing -WebSession $cust
Check "Sau dang xuat khong con ten nguoi dung" (-not ($after.Content -match '>khachhang1<'))
$r = Invoke-WebRequest -Uri "$base/Shop/AddToCart" -Method Post -UseBasicParsing -WebSession $cust -Headers @{ "RequestVerificationToken" = (Get-Token $after.Content); "X-Requested-With" = "XMLHttpRequest" } -Body @{ productId = $productId; quantity = 1 }
Check "Sau dang xuat them gio bi chan lai" ($r.Content -match '"requireLogin":true')

Write-Host "`n=== 11. Chat AI (widget) ===" -ForegroundColor Cyan
$chat = Post-NoThrow "$base/Chat/SendMessage" $anon (@{ message = "Xin chao" } | ConvertTo-Json) @{ "Content-Type" = "application/json" }
Check "POST /Chat/SendMessage tra ve JSON (khong loi 500)" ($chat.StatusCode -eq 200) "nhan $($chat.StatusCode): $($chat.Content.Substring(0,[Math]::Min(200,$chat.Content.Length)))"
Check "Chat widget duoc include trong layout" ((Invoke-WebRequest -Uri "$base/" -UseBasicParsing -WebSession $anon).Content -match 'chat')

Write-Host "`n================================" -ForegroundColor Cyan
Write-Host "KET QUA: $($script:pass) PASS / $($script:fail) FAIL" -ForegroundColor $(if ($script:fail -eq 0) { "Green" } else { "Yellow" })
if ($script:fail -gt 0) { Write-Host "Cac test FAIL:" -ForegroundColor Red; $script:failList | ForEach-Object { Write-Host " - $_" -ForegroundColor Red } }
exit $script:fail
