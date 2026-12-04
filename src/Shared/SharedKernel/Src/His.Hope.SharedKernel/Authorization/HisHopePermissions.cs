using System.Collections.Frozen;
using System.Collections.ObjectModel;

namespace His.Hope.SharedKernel.Authorization;

/// <summary>
/// Central registry of all permission codes in the His.Hope hospital system.
/// Permissions are organized by module and follow the pattern: {module}.{action}
/// NEW PERMISSIONS MUST BE REGISTERED HERE and then seeded in the database.
/// </summary>
public static class HisHopePermissions
{
    public static class Facilities
    {
        public const string Cross = "facility.cross";
    }

    // ──────────────────────────────────────────────
    // Patients Module
    // ──────────────────────────────────────────────
    public static class Patients
    {
        public const string View = "patients.view";
        public const string Create = "patients.create";
        public const string Update = "patients.update";
        public const string Delete = "patients.delete";
        public const string Export = "patients.export";
        public const string Manage = "patients.manage";
    }

    // ──────────────────────────────────────────────
    // Appointments Module
    // ──────────────────────────────────────────────
    public static class Appointments
    {
        public const string View = "appointments.view";
        public const string Create = "appointments.create";
        public const string Update = "appointments.update";
        public const string Cancel = "appointments.cancel";
        public const string CheckIn = "appointments.check-in";
        public const string Manage = "appointments.manage";
    }

    // ──────────────────────────────────────────────
    // Clinical / Encounters Module
    // ──────────────────────────────────────────────
    public static class Clinical
    {
        public const string View = "clinical.view";
        public const string Create = "clinical.create";
        public const string Update = "clinical.update";
        public const string Sign = "clinical.sign";
        public const string Delete = "clinical.delete";
        public const string Manage = "clinical.manage";
    }

    // ──────────────────────────────────────────────
    // Lab Orders Module
    // ──────────────────────────────────────────────
    public static class LabOrders
    {
        public const string View = "lab.view";
        public const string Create = "lab.create";
        public const string Update = "lab.update";
        public const string Result = "lab.result";
        public const string Approve = "lab.approve";
        public const string Cancel = "lab.cancel";
        public const string Manage = "lab.manage";
        public const string AlertAcknowledge = "lab.alert.acknowledge";
        public const string AlertResolve = "lab.alert.resolve";
    }

    // ──────────────────────────────────────────────
    // Billing / Invoices Module
    // ──────────────────────────────────────────────
    public static class Billing
    {
        public const string View = "billing.view";
        public const string Create = "billing.create";
        public const string Update = "billing.update";
        public const string Void = "billing.void";
        public const string Pay = "billing.pay";
        public const string Manage = "billing.manage";
    }

    // ──────────────────────────────────────────────
    // Pharmacy / Medications Module
    // ──────────────────────────────────────────────
    public static class Pharmacy
    {
        public const string View = "pharmacy.view";
        public const string Create = "pharmacy.create";
        public const string Update = "pharmacy.update";
        public const string Dispense = "pharmacy.dispense";
        public const string Cancel = "pharmacy.cancel";
        public const string Manage = "pharmacy.manage";
    }

    // ──────────────────────────────────────────────
    // Admin / Identity Module
    // ──────────────────────────────────────────────
    public static class Admin
    {
        public const string UsersRead = "admin.users.read";
        public const string UsersWrite = "admin.users.write";
        public const string RolesRead = "admin.roles.read";
        public const string RolesWrite = "admin.roles.write";
        public const string PermissionsRead = "admin.permissions.read";
        public const string PermissionsWrite = "admin.permissions.write";
        public const string SettingsRead = "admin.settings.read";
        public const string SettingsWrite = "admin.settings.write";
        public const string AuditRead = "admin.audit.read";
        public const string ClientsRead = "admin.clients.read";
        public const string ClientsWrite = "admin.clients.write";
        public const string BreakGlassRead = "admin.breakglass.read";
        public const string BreakGlassWrite = "admin.breakglass.write";
        public const string PolicySimulate = "admin.policy.simulate";
        public const string SessionsRead = "admin.sessions.read";
        public const string SessionsRevoke = "admin.sessions.revoke";
        public const string CredentialReset = "admin.credentials.reset";
        public const string ProvisioningManage = "admin.provisioning.manage";
        public const string SecuritySignalsManage = "admin.security-signals.manage";
    }

    // ──────────────────────────────────────────────
    // Reports Module
    // ──────────────────────────────────────────────
    public static class Reports
    {
        public const string View = "reports.view";
        public const string Export = "reports.export";
        public const string Manage = "reports.manage";
    }

    // ──────────────────────────────────────────────
    // Platform dashboard module
    // ──────────────────────────────────────────────
    public static class Dashboard
    {
        public const string View = "dashboard.view";
        public const string Manage = "dashboard.manage";
    }

    // ──────────────────────────────────────────────
    // Commerce / B2B ordering module
    // ──────────────────────────────────────────────
    public static class Commerce
    {
        public const string CatalogView = "commerce.catalog.view";
        public const string OrdersCreate = "commerce.orders.create";
        public const string OrdersView = "commerce.orders.view";
        public const string OrdersUpdate = "commerce.orders.update";
        public const string ProfileManage = "commerce.profile.manage";
        public const string NotificationsView = "commerce.notifications.view";
        public const string RfqCreate = "commerce.rfq.create";
        public const string RfqView = "commerce.rfq.view";
        public const string RfqRespond = "commerce.rfq.respond";
        /// <summary>Buyer companies: create, edit, status, members, invitations, price tiers.</summary>
        public const string CustomersManage = "commerce.customers.manage";
        /// <summary>Release or refuse orders held in credit review.</summary>
        public const string CreditApprove = "commerce.credit.approve";
        /// <summary>Record payments, credit notes and adjustments in a company's receivables.</summary>
        public const string ReceivablesRecord = "commerce.receivables.record";
    }

    // ──────────────────────────────────────────────
    // Content / CMS module
    // ──────────────────────────────────────────────
    public static class Content
    {
        public const string Read = "content.read";
        public const string Manage = "content.manage";
        public const string InquiriesView = "content.inquiries.view";
    }

    // ──────────────────────────────────────────────
    // Manufacturing field operations module
    // ──────────────────────────────────────────────
    public static class Manufacturing
    {
        public const string ProductionExecute = "manufacturing.production.execute";
        public const string QualityInspect = "manufacturing.quality.inspect";
        public const string QualityApprove = "manufacturing.quality.approve";
        public const string RecipeApprove = "manufacturing.recipe.approve";
        public const string SpecificationApprove = "manufacturing.specification.approve";
        public const string SopApprove = "manufacturing.sop.approve";
        public const string BusinessSign = "manufacturing.business.sign";
        public const string MaintenanceComplete = "manufacturing.maintenance.complete";
        public const string CostManage = "manufacturing.cost.manage";
        public const string MasterDataManage = "manufacturing.masterdata.manage";
        public const string UomManage = "manufacturing.uom.manage";
        public const string InventoryManage = "manufacturing.inventory.manage";
        public const string ProcurementManage = "manufacturing.procurement.manage";
        public const string ProcurementApprove = "manufacturing.procurement.approve";
        public const string MaintenanceManage = "manufacturing.maintenance.manage";
        public const string PlanningManage = "manufacturing.planning.manage";
        public const string RecipeManage = "manufacturing.recipe.manage";
        public const string ProductionPlan = "manufacturing.production.plan";
        public const string AuditRead = "manufacturing.audit.read";
    }

    // ──────────────────────────────────────────────
    // OpenShip tailnet consoles (Headscale, Grafana, Vault, Headplane)
    // ──────────────────────────────────────────────
    public static class OpenShip
    {
        /// <summary>
        /// Time-boxed console write. Granted only through an approved
        /// break-glass request; IdentityService reports the expiry as
        /// <c>writeUntil</c> in the OpenShip console-access lookup.
        /// </summary>
        public const string ConsoleWrite = "openship.console.write";

        /// <summary>
        /// Time-boxed root SSH on OpenShip K3s nodes. Break-glass only; while
        /// active, OpenShip access tokens carry the
        /// <c>openship-breakglass-node-admin</c> group.
        /// </summary>
        public const string NodeRoot = "openship.node.root";

        /// <summary>
        /// Time-boxed Kubernetes cluster-admin on the OpenShip cluster.
        /// Break-glass only; while active, OpenShip access tokens carry the
        /// <c>openship-breakglass-cluster-admin</c> group.
        /// </summary>
        public const string ClusterAdmin = "openship.cluster.admin";

        /// <summary>Permissions that may only ever be granted through break-glass.</summary>
        public static readonly IReadOnlySet<string> BreakGlassOnly =
            new HashSet<string>(StringComparer.Ordinal) { ConsoleWrite, NodeRoot, ClusterAdmin };
    }

    // ──────────────────────────────────────────────
    // Zero Trust exceptions (break-glass only)
    // ──────────────────────────────────────────────
    public static class ZeroTrust
    {
        /// <summary>
        /// Exempts the subject from the operator device posture gate on OpenShip console
        /// access while an approved break-glass request for it is active (incident response).
        /// </summary>
        public const string DeviceExempt = "zerotrust.device.exempt";

        /// <summary>Permissions that may only ever be granted through break-glass.</summary>
        public static readonly IReadOnlySet<string> BreakGlassOnly =
            new HashSet<string>(StringComparer.Ordinal) { DeviceExempt };
    }

    // ──────────────────────────────────────────────
    // All Permissions - for enumeration and seeding
    // ──────────────────────────────────────────────

    /// <summary>
    /// Complete list of all permission codes in the system.
    /// Used for seeding, validation, and enumeration.
    /// </summary>
    public static readonly FrozenSet<string> All = new[]
    {
        Facilities.Cross,
        // Patients
        Patients.View, Patients.Create, Patients.Update, Patients.Delete,
        Patients.Export, Patients.Manage,

        // Appointments
        Appointments.View, Appointments.Create, Appointments.Update,
        Appointments.Cancel, Appointments.CheckIn, Appointments.Manage,

        // Clinical / Encounters
        Clinical.View, Clinical.Create, Clinical.Update, Clinical.Sign,
        Clinical.Delete, Clinical.Manage,

        // Lab Orders
        LabOrders.View, LabOrders.Create, LabOrders.Update, LabOrders.Result,
        LabOrders.Approve, LabOrders.Cancel, LabOrders.Manage,
        LabOrders.AlertAcknowledge, LabOrders.AlertResolve,

        // Billing
        Billing.View, Billing.Create, Billing.Update, Billing.Void,
        Billing.Pay, Billing.Manage,

        // Pharmacy
        Pharmacy.View, Pharmacy.Create, Pharmacy.Update, Pharmacy.Dispense,
        Pharmacy.Cancel, Pharmacy.Manage,

        // Admin
        Admin.UsersRead, Admin.UsersWrite, Admin.RolesRead, Admin.RolesWrite,
        Admin.PermissionsRead, Admin.PermissionsWrite,
        Admin.SettingsRead, Admin.SettingsWrite, Admin.AuditRead,
        Admin.ClientsRead, Admin.ClientsWrite,
        Admin.BreakGlassRead, Admin.BreakGlassWrite, Admin.PolicySimulate,
        Admin.SessionsRead, Admin.SessionsRevoke, Admin.CredentialReset,
        Admin.ProvisioningManage, Admin.SecuritySignalsManage,

        // Reports
        Reports.View, Reports.Export, Reports.Manage,

        // Dashboard
        Dashboard.View, Dashboard.Manage,

        // Commerce
        Commerce.CatalogView, Commerce.OrdersCreate, Commerce.OrdersView,
        Commerce.OrdersUpdate, Commerce.ProfileManage, Commerce.NotificationsView,
        Commerce.RfqCreate, Commerce.RfqView, Commerce.RfqRespond,
        Commerce.CustomersManage, Commerce.CreditApprove, Commerce.ReceivablesRecord,

        // Content
        Content.Read, Content.Manage, Content.InquiriesView,

        // Manufacturing field operations
        Manufacturing.ProductionExecute, Manufacturing.QualityInspect, Manufacturing.QualityApprove,
        Manufacturing.RecipeApprove, Manufacturing.SpecificationApprove,
        Manufacturing.SopApprove, Manufacturing.BusinessSign,
        Manufacturing.MaintenanceComplete,
        Manufacturing.CostManage,
        Manufacturing.MasterDataManage, Manufacturing.UomManage, Manufacturing.InventoryManage, Manufacturing.ProcurementManage, Manufacturing.ProcurementApprove, Manufacturing.MaintenanceManage, Manufacturing.PlanningManage, Manufacturing.RecipeManage, Manufacturing.ProductionPlan,
        Manufacturing.AuditRead,

        // OpenShip consoles and infrastructure (break-glass only)
        OpenShip.ConsoleWrite,
        OpenShip.NodeRoot,
        OpenShip.ClusterAdmin,

        // Zero Trust exceptions (break-glass only)
        ZeroTrust.DeviceExempt,
    }.ToFrozenSet();

    /// <summary>
    /// All permissions grouped by module with display names and descriptions.
    /// Used for UI rendering and seed data generation.
    /// </summary>
    public static readonly FrozenSet<PermissionDescriptor> AllDescriptors = new PermissionDescriptor[]
    {
        new(Facilities.Cross, "Truy cập liên cơ sở", "Phạm vi dữ liệu", "Cho phép truy cập dữ liệu của nhiều cơ sở y tế"),
        // Patients
        new(Patients.View, "Xem bệnh nhân", "Bệnh nhân", "Xem thông tin bệnh nhân"),
        new(Patients.Create, "Thêm bệnh nhân", "Bệnh nhân", "Tạo hồ sơ bệnh nhân mới"),
        new(Patients.Update, "Cập nhật bệnh nhân", "Bệnh nhân", "Chỉnh sửa thông tin bệnh nhân"),
        new(Patients.Delete, "Xóa bệnh nhân", "Bệnh nhân", "Xóa hồ sơ bệnh nhân"),
        new(Patients.Export, "Xuất dữ liệu bệnh nhân", "Bệnh nhân", "Xuất danh sách bệnh nhân"),
        new(Patients.Manage, "Quản lý bệnh nhân", "Bệnh nhân", "Toàn quyền quản lý bệnh nhân"),

        // Appointments
        new(Appointments.View, "Xem lịch hẹn", "Lịch hẹn", "Xem lịch hẹn khám bệnh"),
        new(Appointments.Create, "Tạo lịch hẹn", "Lịch hẹn", "Đặt lịch hẹn mới"),
        new(Appointments.Update, "Cập nhật lịch hẹn", "Lịch hẹn", "Chỉnh sửa lịch hẹn"),
        new(Appointments.Cancel, "Hủy lịch hẹn", "Lịch hẹn", "Hủy lịch hẹn khám"),
        new(Appointments.CheckIn, "Check-in lịch hẹn", "Lịch hẹn", "Xác nhận bệnh nhân đến khám"),
        new(Appointments.Manage, "Quản lý lịch hẹn", "Lịch hẹn", "Toàn quyền quản lý lịch hẹn"),

        // Clinical
        new(Clinical.View, "Xem hồ sơ bệnh án", "Lâm sàng", "Xem hồ sơ bệnh án"),
        new(Clinical.Create, "Tạo hồ sơ bệnh án", "Lâm sàng", "Tạo hồ sơ khám bệnh mới"),
        new(Clinical.Update, "Cập nhật hồ sơ", "Lâm sàng", "Cập nhật thông tin khám bệnh"),
        new(Clinical.Sign, "Ký hồ sơ bệnh án", "Lâm sàng", "Ký điện tử hồ sơ bệnh án"),
        new(Clinical.Delete, "Xóa hồ sơ", "Lâm sàng", "Xóa hồ sơ khám bệnh"),
        new(Clinical.Manage, "Quản lý lâm sàng", "Lâm sàng", "Toàn quyền quản lý lâm sàng"),

        // Lab Orders
        new(LabOrders.View, "Xem xét nghiệm", "Xét nghiệm", "Xem phiếu xét nghiệm"),
        new(LabOrders.Create, "Tạo xét nghiệm", "Xét nghiệm", "Tạo phiếu xét nghiệm mới"),
        new(LabOrders.Update, "Cập nhật xét nghiệm", "Xét nghiệm", "Cập nhật thông tin xét nghiệm"),
        new(LabOrders.Result, "Nhập kết quả", "Xét nghiệm", "Nhập kết quả xét nghiệm"),
        new(LabOrders.Approve, "Phê duyệt kết quả", "Xét nghiệm", "Phê duyệt kết quả xét nghiệm"),
        new(LabOrders.Cancel, "Hủy xét nghiệm", "Xét nghiệm", "Hủy phiếu xét nghiệm"),
        new(LabOrders.Manage, "Quản lý xét nghiệm", "Xét nghiệm", "Toàn quyền quản lý xét nghiệm"),
        new(LabOrders.AlertAcknowledge, "Xác nhận cảnh báo", "Xét nghiệm", "Xác nhận đã tiếp nhận cảnh báo nghiêm trọng"),
        new(LabOrders.AlertResolve, "Đóng cảnh báo", "Xét nghiệm", "Đóng cảnh báo nghiêm trọng sau khi xử lý"),

        // Billing
        new(Billing.View, "Xem hóa đơn", "Thanh toán", "Xem hóa đơn thanh toán"),
        new(Billing.Create, "Tạo hóa đơn", "Thanh toán", "Tạo hóa đơn mới"),
        new(Billing.Update, "Cập nhật hóa đơn", "Thanh toán", "Cập nhật thông tin hóa đơn"),
        new(Billing.Void, "Hủy hóa đơn", "Thanh toán", "Hủy hóa đơn"),
        new(Billing.Pay, "Thanh toán", "Thanh toán", "Ghi nhận thanh toán"),
        new(Billing.Manage, "Quản lý thanh toán", "Thanh toán", "Toàn quyền quản lý thanh toán"),

        // Pharmacy
        new(Pharmacy.View, "Xem thuốc", "Dược phẩm", "Xem thông tin thuốc và đơn thuốc"),
        new(Pharmacy.Create, "Thêm thuốc", "Dược phẩm", "Thêm thuốc mới vào danh mục"),
        new(Pharmacy.Update, "Cập nhật thuốc", "Dược phẩm", "Cập nhật thông tin thuốc"),
        new(Pharmacy.Dispense, "Cấp phát thuốc", "Dược phẩm", "Cấp phát thuốc cho bệnh nhân"),
        new(Pharmacy.Cancel, "Hủy đơn thuốc", "Dược phẩm", "Hủy đơn thuốc"),
        new(Pharmacy.Manage, "Quản lý dược phẩm", "Dược phẩm", "Toàn quyền quản lý dược phẩm"),

        // Admin
        new(Admin.UsersRead, "Xem người dùng", "Quản trị", "Xem danh sách người dùng"),
        new(Admin.UsersWrite, "Quản lý người dùng", "Quản trị", "Tạo/sửa/xóa người dùng"),
        new(Admin.RolesRead, "Xem vai trò", "Quản trị", "Xem danh sách vai trò"),
        new(Admin.RolesWrite, "Quản lý vai trò", "Quản trị", "Tạo/sửa/xóa vai trò"),
        new(Admin.PermissionsRead, "Xem quyền", "Quản trị", "Xem danh sách quyền"),
        new(Admin.PermissionsWrite, "Quản lý quyền", "Quản trị", "Gán quyền cho vai trò"),
        new(Admin.SettingsRead, "Xem cấu hình", "Quản trị", "Xem cấu hình hệ thống"),
        new(Admin.SettingsWrite, "Cập nhật cấu hình", "Quản trị", "Thay đổi cấu hình hệ thống"),
        new(Admin.AuditRead, "Xem nhật ký", "Quản trị", "Xem nhật ký kiểm toán"),
        new(Admin.ClientsRead, "Xem OIDC clients", "Quản trị", "Xem ứng dụng đã đăng ký"),
        new(Admin.ClientsWrite, "Quản lý OIDC clients", "Quản trị", "Tạo, sửa, xóa và xoay secret ứng dụng"),
        new(Admin.BreakGlassRead, "Xem break-glass", "Quản trị", "Xem các yêu cầu truy cập khẩn cấp"),
        new(Admin.BreakGlassWrite, "Quản lý break-glass", "Quản trị", "Tạo, phê duyệt và thu hồi truy cập khẩn cấp"),
        new(Admin.PolicySimulate, "Mô phỏng policy", "Quản trị", "Mô phỏng quyết định permission/facility ở Identity Service"),
        new(Admin.SessionsRead, "Xem session", "Quản trị", "Xem các session đang hoạt động của người dùng"),
        new(Admin.SessionsRevoke, "Thu hồi session", "Quản trị", "Thu hồi session và token của người dùng"),
        new(Admin.CredentialReset, "Reset credential", "Quản trị", "Reset MFA hoặc passkey của người dùng"),
        new(Admin.ProvisioningManage, "Vận hành provisioning", "Quản trị", "Reconcile và điều phối provisioning jobs"),
        new(Admin.SecuritySignalsManage, "Vận hành security signals", "Quản trị", "Retry SSF/CAEP delivery outbox"),

        // Reports
        new(Reports.View, "Xem báo cáo", "Báo cáo", "Xem báo cáo thống kê"),
        new(Reports.Export, "Xuất báo cáo", "Báo cáo", "Xuất báo cáo ra file"),
        new(Reports.Manage, "Quản lý báo cáo", "Báo cáo", "Toàn quyền quản lý báo cáo"),

        // Dashboard
        new(Dashboard.View, "Xem dashboard vận hành", "Dashboard", "Xem log, metric, trace và trạng thái dịch vụ"),
        new(Dashboard.Manage, "Quản lý dashboard vận hành", "Dashboard", "Khởi động, dừng hoặc khởi động lại dịch vụ"),

        // Commerce
        new(Commerce.CatalogView, "Xem catalog", "Commerce", "Xem danh mục sản phẩm B2B"),
        new(Commerce.OrdersCreate, "Tạo đơn hàng", "Commerce", "Đặt hàng từ catalog"),
        new(Commerce.OrdersView, "Xem đơn hàng", "Commerce", "Xem đơn hàng trong tenant"),
        new(Commerce.OrdersUpdate, "Cập nhật đơn hàng", "Commerce", "Fulfill hoặc cập nhật trạng thái đơn"),
        new(Commerce.ProfileManage, "Quản lý hồ sơ buyer", "Commerce", "Cập nhật thông tin liên hệ buyer"),
        new(Commerce.NotificationsView, "Xem thông báo", "Commerce", "Xem thông báo đơn hàng"),
        new(Commerce.RfqCreate, "Tạo RFQ", "Commerce", "Gửi yêu cầu báo giá"),
        new(Commerce.RfqView, "Xem RFQ", "Commerce", "Xem yêu cầu báo giá"),
        new(Commerce.RfqRespond, "Phản hồi RFQ", "Commerce", "Trả lời báo giá cho buyer"),
        new(Commerce.CustomersManage, "Quản lý công ty khách hàng", "Commerce", "Tạo/sửa công ty buyer, thành viên, lời mời, hạng giá, điều khoản thanh toán"),
        new(Commerce.CreditApprove, "Duyệt tín dụng", "Commerce", "Cho đi tiếp hoặc từ chối đơn vượt hạn mức tín dụng"),
        new(Commerce.ReceivablesRecord, "Ghi nhận công nợ", "Commerce", "Ghi thanh toán, giảm trừ, điều chỉnh công nợ khách hàng"),

        // Content
        new(Content.Read, "Xem nội dung", "Content", "Xem nội dung công khai đã publish"),
        new(Content.Manage, "Quản lý nội dung", "Content", "CMS banners, bài viết, story blocks"),
        new(Content.InquiriesView, "Xem hỏi hợp tác", "Content", "Xem form hợp tác kinh doanh"),

        // Manufacturing field operations
        new(Manufacturing.ProductionExecute, "Thực thi sản xuất", "Manufacturing", "Ghi nhận công đoạn và sản lượng tại hiện trường"),
        new(Manufacturing.QualityInspect, "Kiểm tra chất lượng", "Manufacturing", "Ghi nhận kiểm tra chất lượng và sai lệch"),
        new(Manufacturing.QualityApprove, "Phê duyệt chất lượng", "Manufacturing", "Phê duyệt hoặc từ chối kết quả chất lượng"),
        new(Manufacturing.RecipeApprove, "Phê duyệt công thức", "Manufacturing", "Phê duyệt vòng đời công thức sản xuất"),
        new(Manufacturing.SpecificationApprove, "Phê duyệt đặc tả", "Manufacturing", "Phê duyệt đặc tả sản phẩm"),
        new(Manufacturing.SopApprove, "Phê duyệt SOP", "Manufacturing", "Phê duyệt và phát hành hướng dẫn thao tác"),
        new(Manufacturing.BusinessSign, "Ký nghiệp vụ", "Manufacturing", "Ký điện tử các hành động nghiệp vụ được ủy quyền"),
        new(Manufacturing.MaintenanceComplete, "Hoàn tất bảo trì", "Manufacturing", "Hoàn tất work order và bằng chứng bảo trì"),
        new(Manufacturing.CostManage, "Quản lý giá vốn", "Manufacturing", "Tính và điều chỉnh giá vốn theo batch"),
        new(Manufacturing.MasterDataManage, "Quản lý dữ liệu gốc sản xuất", "Manufacturing", "Sản phẩm, vật tư, nhà máy, kho và vị trí lưu trữ"),
        new(Manufacturing.UomManage, "Quản lý đơn vị tính dùng chung", "Manufacturing", "Đơn vị tính và quy đổi dùng chung cho mọi tenant, chỉ quản trị nền tảng"),
        new(Manufacturing.InventoryManage, "Quản lý tồn kho", "Manufacturing", "Tạo lô, giữ hàng, nhả giữ hàng và phân bổ bán hàng"),
        new(Manufacturing.ProcurementManage, "Quản lý mua hàng", "Manufacturing", "Nhà cung cấp, RFQ, báo giá, đơn mua và nhận hàng"),
        new(Manufacturing.ProcurementApprove, "Phê duyệt mua hàng", "Manufacturing", "Duyệt trạng thái đơn mua, nhà cung cấp và vật tư theo nhà cung cấp"),
        new(Manufacturing.MaintenanceManage, "Quản lý bảo trì", "Manufacturing", "Máy, kế hoạch bảo trì, lệnh công việc, dừng máy và hiệu chuẩn"),
        new(Manufacturing.PlanningManage, "Quản lý kế hoạch", "Manufacturing", "Dự báo, doanh số thực tế và dữ liệu kế hoạch"),
        new(Manufacturing.RecipeManage, "Soạn công thức", "Manufacturing", "Tạo và nộp công thức sản xuất để phê duyệt"),
        new(Manufacturing.ProductionPlan, "Lập lệnh sản xuất", "Manufacturing", "Tạo, phát hành và hủy lệnh sản xuất"),
        new(Manufacturing.AuditRead, "Xem nhật ký thay đổi sản xuất", "Manufacturing", "Xem nhật ký giá trị trước/sau và kiểm tra chuỗi hash chống sửa"),

        // OpenShip consoles
        new(OpenShip.ConsoleWrite, "Ghi trên console OpenShip", "OpenShip", "Quyền ghi tạm thời trên console tailnet OpenShip, chỉ cấp qua break-glass"),
        new(OpenShip.NodeRoot, "Root trên node OpenShip", "OpenShip", "Quyền SSH root tạm thời trên node K3s OpenShip, chỉ cấp qua break-glass"),
        new(OpenShip.ClusterAdmin, "Cluster-admin K3s OpenShip", "OpenShip", "Quyền cluster-admin Kubernetes tạm thời trên cluster OpenShip, chỉ cấp qua break-glass"),

        // Zero Trust exceptions
        new(ZeroTrust.DeviceExempt, "Miễn kiểm tra thiết bị", "Zero Trust", "Tạm miễn yêu cầu thiết bị đạt chuẩn khi truy cập console OpenShip, chỉ cấp qua break-glass"),
    }.ToFrozenSet();

    /// <summary>
    /// Returns true if the given permission code is registered in the system.
    /// </summary>
    public static bool IsValid(string permissionCode) => All.Contains(permissionCode);

    public static PermissionDescriptor? FindDescriptor(string permissionCode) =>
        AllDescriptors.FirstOrDefault(permission =>
            string.Equals(permission.Code, permissionCode, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Describes a single permission with its code, display name, group, and description.
/// Used for UI rendering and database seeding.
/// </summary>
public sealed record PermissionDescriptor(
    string Code,
    string Name,
    string Group,
    string? Description = null)
{
    public string Owner => Code.StartsWith("admin.", StringComparison.OrdinalIgnoreCase)
        ? "identity-service"
        : $"{Code.Split('.', 2)[0]}-service";

    public int Version => 1;

    public string RiskTier => Code.Contains("credential", StringComparison.OrdinalIgnoreCase)
        || Code.Contains("break", StringComparison.OrdinalIgnoreCase)
        || Code.EndsWith(".delete", StringComparison.OrdinalIgnoreCase)
        || Code.EndsWith(".revoke", StringComparison.OrdinalIgnoreCase)
        ? "high"
        : "standard";

    public string RequiredAssurance => RiskTier == "high" ? "mfa" : "standard";

    public string AuditClass => RiskTier == "high"
        ? "security"
        : Code.Contains("export", StringComparison.OrdinalIgnoreCase)
            || Code.Contains("audit", StringComparison.OrdinalIgnoreCase)
            ? "compliance"
            : "authorization";

    public bool IsDeprecated => false;

    public string? ReplacedBy => null;
}
