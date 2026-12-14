using Application.Abstractions.Audit;
using Application.AuditLogs;

namespace Infrastructure.AuditLogs;

internal sealed class AuditRedactionService : IAuditRedactionService
{
    private static readonly Dictionary<string, (string Ar, string En)> ActionLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Create"] = ("إنشاء", "Create"),
        ["Created"] = ("تم الإنشاء", "Created"),
        ["Update"] = ("تعديل", "Update"),
        ["Updated"] = ("تم التعديل", "Updated"),
        ["Delete"] = ("حذف", "Delete"),
        ["Deleted"] = ("تم الحذف", "Deleted"),
        ["Submit"] = ("إرسال للتدقيق", "Submit"),
        ["Submitted"] = ("تم الإرسال للتدقيق", "Submitted"),
        ["Review"] = ("مراجعة", "Review"),
        ["Reviewed"] = ("تمت المراجعة", "Reviewed"),
        ["Post"] = ("ترحيل", "Post"),
        ["Posted"] = ("تم الترحيل", "Posted"),
        ["Cancel"] = ("إلغاء", "Cancel"),
        ["Cancelled"] = ("تم الإلغاء", "Cancelled"),
        ["Reject"] = ("رفض", "Reject"),
        ["Rejected"] = ("تم الرفض", "Rejected"),
        ["ReturnToDraft"] = ("إعادة للمسودة", "Return to Draft"),
        ["ReturnedToDraft"] = ("تمت الإعادة للمسودة", "Returned to Draft"),
        ["Reverse"] = ("عكس", "Reverse"),
        ["Reversed"] = ("تم العكس", "Reversed"),
        ["Transfer"] = ("نقل", "Transfer"),
        ["Transferred"] = ("تم النقل", "Transferred"),
        ["Assign"] = ("تسليم عهدة", "Assign Custody"),
        ["Assigned"] = ("تم تسليم العهدة", "Assigned Custody"),
        ["Return"] = ("إرجاع", "Return"),
        ["Returned"] = ("تم الإرجاع", "Returned"),
        ["Close"] = ("إغلاق", "Close"),
        ["Closed"] = ("تم الإغلاق", "Closed"),
        ["Record"] = ("تسجيل", "Record"),
        ["Recorded"] = ("تم التسجيل", "Recorded"),
        ["SetStatus"] = ("تغيير الحالة", "Change Status"),
        ["SetSignedCopy"] = ("إرفاق الأصل الموقع", "Attach Signed Copy"),
        ["Archive"] = ("أرشفة", "Archive"),
        ["Archived"] = ("تمت الأرشفة", "Archived"),
        ["Authenticate"] = ("تسجيل دخول", "Authenticate"),
        ["TokenRefresh"] = ("تجديد الجلسة", "Token Refresh"),
        ["RevokeTokens"] = ("إلغاء الجلسات", "Revoke Tokens"),
        ["Logout"] = ("تسجيل خروج", "Logout")
    };

    private static readonly Dictionary<string, (string Ar, string En)> EntityTypeLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["User"] = ("مستخدم", "User"),
        ["Role"] = ("دور", "Role"),
        ["RolePermission"] = ("صلاحية دور", "Role Permission"),
        ["RoleAllowedScopeType"] = ("نوع نطاق مسموح للدور", "Role Allowed Scope Type"),
        ["UserRoleScope"] = ("نطاق دور المستخدم", "User Role Scope"),
        ["Organization"] = ("مؤسسة", "Organization"),
        ["Site"] = ("موقع", "Site"),
        ["OrganizationalUnit"] = ("وحدة تنظيمية", "Organizational Unit"),
        ["Employee"] = ("موظف", "Employee"),
        ["ExternalParty"] = ("جهة خارجية", "External Party"),
        ["UnitOfMeasure"] = ("وحدة قياس", "Unit of Measure"),
        ["MaterialDomain"] = ("مجال مواد", "Material Domain"),
        ["MaterialCategory"] = ("فئة مواد", "Material Category"),
        ["MaterialFamily"] = ("عائلة مواد", "Material Family"),
        ["Material"] = ("مادة", "Material"),
        ["MaterialUnitConversion"] = ("معامل تحويل وحدة", "Unit Conversion"),
        ["Warehouse"] = ("مستودع", "Warehouse"),
        ["WarehouseInitializationState"] = ("حالة تهيئة مستودع", "Warehouse Initialization State"),
        ["WarehouseCapability"] = ("قدرة مستودع", "Warehouse Capability"),
        ["WarehouseCapabilityOperation"] = ("عملية قدرة مستودع", "Warehouse Capability Operation"),
        ["WarehouseMaterialSetting"] = ("إعداد مادة في مستودع", "Warehouse Material Setting"),
        ["WarehouseDocument"] = ("مستند مستودعي", "Warehouse Document"),
        ["DocumentLine"] = ("بند مستند", "Document Line"),
        ["DocumentAttachment"] = ("مرفق مستند", "Document Attachment"),
        ["StockMovement"] = ("حركة مخزنية", "Stock Movement"),
        ["InventoryBalance"] = ("رصيد مخزني", "Inventory Balance"),
        ["Asset"] = ("أصل ثابت", "Asset"),
        ["AssetMovementHistory"] = ("سجل حركة أصل", "Asset Movement History"),
        ["Custody"] = ("عهدة أصل", "Asset Custody"),
        ["CustodyHistory"] = ("سجل حركة عهدة", "Custody History"),
        ["DocumentLineAssetSelection"] = ("تحديد أصل لبند", "Line Asset Selection"),
        ["DocumentLineAssetInput"] = ("إدخال أصل لبند", "Line Asset Input"),
        ["ReceivingInfo"] = ("بيانات استلام", "Receiving Info"),
        ["IssueTo"] = ("بيانات جهة الصرف", "Issue To Info"),
        ["TransferInfo"] = ("بيانات نقل", "Transfer Info"),
        ["ReturnInfo"] = ("بيانات إرجاع", "Return Info"),
        ["InventoryCount"] = ("عملية جرد", "Inventory Count"),
        ["InventoryCountLine"] = ("بند جرد", "Inventory Count Line"),
        ["InventoryCountScopeMaterial"] = ("نطاق مادة في الجرد", "Inventory Count Material Scope"),
        ["InventoryAdjustment"] = ("تسوية مخزنية", "Inventory Adjustment"),
        ["AdjustmentLine"] = ("بند تسوية", "Adjustment Line"),
        ["TrackedMaterialUnit"] = ("وحدة مادة متتبعة (معمرة)", "Tracked Material Unit"),
        ["DurableCustodyAllocation"] = ("تخصيص عهدة معمرة (كمية)", "Durable Custody Allocation"),
        ["DurableCustodyHistory"] = ("سجل عهدة معمرة", "Durable Custody History"),
        ["DurableCustody"] = ("عهدة معمرة", "Durable Custody")
    };

    private static readonly Dictionary<string, (string Ar, string En)> FieldLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["name"] = ("الاسم", "Name"),
        ["name_ar"] = ("الاسم بالعربية", "Arabic Name"),
        ["name_en"] = ("الاسم بالإنجليزية", "English Name"),
        ["code"] = ("الرمز", "Code"),
        ["status"] = ("الحالة", "Status"),
        ["description"] = ("الوصف", "Description"),
        ["quantity"] = ("الكمية", "Quantity"),
        ["active_quantity"] = ("الكمية النشطة", "Active Quantity"),
        ["returned_quantity"] = ("الكمية المرجعة", "Returned Quantity"),
        ["issued_quantity"] = ("الكمية المصروفة", "Issued Quantity"),
        ["serial_number"] = ("الرقم التسلسلي", "Serial Number"),
        ["asset_number"] = ("رقم الأصل", "Asset Number"),
        ["holder_type"] = ("نوع الحائز", "Holder Type"),
        ["holder_id"] = ("معرف الحائز", "Holder ID"),
        ["custody_kind"] = ("نوع العهدة", "Custody Kind"),
        ["document_id"] = ("معرف المستند", "Document ID"),
        ["warehouse_id"] = ("معرف المستودع", "Warehouse ID"),
        ["material_id"] = ("معرف المادة", "Material ID"),
        ["employee_id"] = ("معرف الموظف", "Employee ID"),
        ["site_id"] = ("معرف الموقع", "Site ID"),
        ["email"] = ("البريد الإلكتروني", "Email"),
        ["phone"] = ("رقم الهاتف", "Phone"),
        ["first_name"] = ("الاسم الأول", "First Name"),
        ["last_name"] = ("اسم العائلة", "Last Name"),
        ["role_id"] = ("معرف الدور", "Role ID"),
        ["scope_type"] = ("نوع النطاق", "Scope Type"),
        ["scope_id"] = ("معرف النطاق", "Scope ID"),
        ["is_active"] = ("نشط", "Is Active"),
        ["note"] = ("ملاحظة", "Note"),
        ["notes"] = ("ملاحظات", "Notes"),
        ["recipient_type"] = ("نوع الجهة المستلمة", "Recipient Type"),
        ["recipient_id"] = ("معرف الجهة المستلمة", "Recipient ID"),
        ["issue_reason"] = ("سبب الصرف", "Issue Reason"),
        ["destination_warehouse_id"] = ("معرف مستودع الوجهة", "Destination Warehouse ID"),
        ["transfer_reason"] = ("سبب التحويل", "Transfer Reason"),
        ["paper_document_number"] = ("رقم المستند الورقي", "Paper Document Number"),
        ["paper_document_year"] = ("سنة المستند الورقي", "Paper Document Year"),
        ["system_reference_number"] = ("رقم المرجع النظامي", "System Reference Number"),

        // Every remaining column the audit interceptor can capture for an audited entity
        // (see AuditEntityRegistry). A column missing here renders as its raw English name in
        // the Arabic audit detail, so AuditFieldLabelCompletenessTests fails the build when
        // an audited column has no label.
        ["abort_reason"] = ("سبب الإيقاف", "Abort Reason"),
        ["aborted_at_utc"] = ("وقت الإيقاف", "Aborted At (UTC)"),
        ["acquisition_date"] = ("تاريخ الاقتناء", "Acquisition Date"),
        ["action"] = ("الإجراء", "Action"),
        ["actual_quantity"] = ("الكمية الفعلية", "Actual Quantity"),
        ["actor_id"] = ("معرف المنفذ", "Actor ID"),
        ["adjustment_id"] = ("معرف التسوية", "Adjustment ID"),
        ["adjustment_kind"] = ("نوع التسوية", "Adjustment Kind"),
        ["archived_at_utc"] = ("وقت الأرشفة", "Archived At (UTC)"),
        ["archived_by"] = ("معرف من قام بالأرشفة", "Archived By"),
        ["as_of_date"] = ("تاريخ الاستحقاق", "As Of Date"),
        ["asset_id"] = ("معرف الأصل", "Asset ID"),
        ["at_utc"] = ("وقت التغيير", "At (UTC)"),
        ["attachment_type"] = ("نوع المرفق", "Attachment Type"),
        ["attributes"] = ("الخصائص", "Attributes"),
        ["base_quantity"] = ("الكمية الأساسية", "Base Quantity"),
        ["base_unit_id"] = ("معرف وحدة الأساس", "Base Unit ID"),
        ["batch_number"] = ("رقم التشغيلة", "Batch Number"),
        ["can_hold_stock"] = ("يمكنه تخزين المخزون", "Can Hold Stock"),
        ["capability_id"] = ("معرف القدرة", "Capability ID"),
        ["catalog_version"] = ("إصدار الكتالوج", "Catalog Version"),
        ["category_id"] = ("معرف الفئة", "Category ID"),
        ["changed_by"] = ("معرف من قام بالتغيير", "Changed By"),
        ["checksum"] = ("بصمة التحقق", "Checksum"),
        ["closed_at_utc"] = ("وقت الإغلاق", "Closed At (UTC)"),
        ["completed_at_utc"] = ("وقت الإتمام", "Completed At (UTC)"),
        ["contact_info"] = ("بيانات الاتصال", "Contact Info"),
        ["count_id"] = ("معرف الجرد", "Count ID"),
        ["count_type"] = ("نوع الجرد", "Count Type"),
        ["created_by_user_id"] = ("معرف المستخدم المنشئ", "Created By User ID"),
        ["custody_id"] = ("معرف العهدة", "Custody ID"),
        ["difference"] = ("الفرق", "Difference"),
        ["disposal_document_id"] = ("معرف مستند التصرف", "Disposal Document ID"),
        ["document_line_id"] = ("معرف بند المستند", "Document Line ID"),
        ["document_status"] = ("حالة المستند", "Document Status"),
        ["document_type"] = ("نوع المستند", "Document Type"),
        ["employee_number"] = ("الرقم الوظيفي", "Employee Number"),
        ["expiry_date"] = ("تاريخ انتهاء الصلاحية", "Expiry Date"),
        ["factor"] = ("معامل التحويل", "Factor"),
        ["family_id"] = ("معرف العائلة", "Family ID"),
        ["file_size"] = ("حجم الملف", "File Size"),
        ["freeze_policy"] = ("سياسة التجميد", "Freeze Policy"),
        ["freeze_policy_reason"] = ("سبب سياسة التجميد", "Freeze Policy Reason"),
        ["from_holder_id"] = ("معرف الحائز السابق", "From Holder ID"),
        ["from_holder_type"] = ("نوع الحائز السابق", "From Holder Type"),
        ["from_status"] = ("الحالة السابقة", "From Status"),
        ["from_unit_id"] = ("معرف الوحدة المصدر", "From Unit ID"),
        ["from_utc"] = ("وقت البداية", "From (UTC)"),
        ["full_name"] = ("الاسم الكامل", "Full Name"),
        ["governorate_code"] = ("رمز المحافظة", "Governorate Code"),
        ["has_expiry"] = ("هل له تاريخ انتهاء", "Has Expiry"),
        ["initialized_at_utc"] = ("وقت التهيئة", "Initialized At (UTC)"),
        ["initialized_by"] = ("معرف من قام بالتهيئة", "Initialized By"),
        ["is_cancelled"] = ("إلغاء تسجيل الأصل", "Is Cancelled"),
        ["is_zero_stock"] = ("مخزون صفري", "Is Zero Stock"),
        ["issue_document_id"] = ("معرف مستند الصرف", "Issue Document ID"),
        ["job_title"] = ("المسمى الوظيفي", "Job Title"),
        ["last_login_utc"] = ("وقت آخر تسجيل دخول", "Last Login At (UTC)"),
        ["last_updated_utc"] = ("وقت آخر تحديث", "Last Updated At (UTC)"),
        ["line_id"] = ("معرف البند", "Line ID"),
        ["line_type"] = ("نوع البند", "Line Type"),
        ["location"] = ("الموقع", "Location"),
        ["malware_scan_clean"] = ("نظيف من فحص البرمجيات الخبيثة", "Malware Scan Clean"),
        ["material_domain_id"] = ("معرف مجال المواد", "Material Domain ID"),
        ["material_kind"] = ("نوع المادة", "Material Kind"),
        ["max_quantity"] = ("الحد الأقصى للكمية", "Max Quantity"),
        ["mime_type"] = ("نوع الملف", "MIME Type"),
        ["min_quantity"] = ("الحد الأدنى للكمية", "Min Quantity"),
        ["moved_at_utc"] = ("وقت النقل", "Moved At (UTC)"),
        ["movement_type"] = ("نوع الحركة", "Movement Type"),
        ["normalized_code"] = ("الرمز الموحد", "Normalized Code"),
        ["normalized_name_ar"] = ("الاسم العربي الموحد", "Normalized Arabic Name"),
        ["opening_as_of_date"] = ("تاريخ الرصيد الافتتاحي", "Opening As Of Date"),
        ["opening_is_zero_stock"] = ("رصيد افتتاحي صفري", "Opening Is Zero Stock"),
        ["opening_type"] = ("نوع الافتتاح", "Opening Type"),
        ["operation_type"] = ("نوع العملية", "Operation Type"),
        ["org_unit_id"] = ("معرف الوحدة التنظيمية", "Org Unit ID"),
        ["organization_id"] = ("معرف المؤسسة", "Organization ID"),
        ["organizational_unit_id"] = ("معرف الوحدة التنظيمية", "Organizational Unit ID"),
        ["original_filename"] = ("اسم الملف الأصلي", "Original Filename"),
        ["original_issue_document_id"] = ("معرف مستند الصرف الأصلي", "Original Issue Document ID"),
        ["parent_category_id"] = ("معرف الفئة الأم", "Parent Category ID"),
        ["parent_id"] = ("معرف العنصر الأب", "Parent ID"),
        ["permission_id"] = ("معرف الصلاحية", "Permission ID"),
        ["planned_at_utc"] = ("وقت التخطيط", "Planned At (UTC)"),
        ["posted_at_utc"] = ("وقت الترحيل", "Posted At (UTC)"),
        ["posted_by"] = ("معرف من قام بالترحيل", "Posted By"),
        ["quantity_delta"] = ("فارق الكمية", "Quantity Delta"),
        ["reason"] = ("السبب", "Reason"),
        ["receipt_line_id"] = ("معرف بند الاستلام", "Receipt Line ID"),
        ["receiving_type"] = ("نوع الاستلام", "Receiving Type"),
        ["reference_sequence"] = ("رقم التسلسل المرجعي", "Reference Sequence"),
        ["reference_site_id"] = ("معرف الموقع المرجعي", "Reference Site ID"),
        ["reference_year"] = ("سنة المرجع", "Reference Year"),
        ["replaces_attachment_id"] = ("معرف المرفق المستبدل", "Replaces Attachment ID"),
        ["return_document_id"] = ("معرف مستند الإرجاع", "Return Document ID"),
        ["return_reason"] = ("سبب الإرجاع", "Return Reason"),
        ["reversal_of_document_id"] = ("معرف المستند المعكوس", "Reversal Of Document ID"),
        ["reversed_at_utc"] = ("وقت العكس", "Reversed At (UTC)"),
        ["reversed_by"] = ("معرف من قام بالعكس", "Reversed By"),
        ["scope_material_domain_id"] = ("معرف مجال المواد في النطاق", "Scope Material Domain ID"),
        ["signed_copy_attachment_id"] = ("معرف مرفق النسخة الموقع", "Signed Copy Attachment ID"),
        ["snapshot_quantity"] = ("كمية اللقطة", "Snapshot Quantity"),
        ["source_base_unit_id"] = ("معرف وحدة الأساس المصدر", "Source Base Unit ID"),
        ["source_conversion_factor"] = ("معامل التحويل المصدر", "Source Conversion Factor"),
        ["source_conversion_from_unit_id"] = ("معرف وحدة التحويل المصدر من", "Source Conversion From Unit ID"),
        ["source_conversion_id"] = ("معرف التحويل المصدر", "Source Conversion ID"),
        ["source_conversion_to_unit_id"] = ("معرف وحدة التحويل المصدر إلى", "Source Conversion To Unit ID"),
        ["source_document_id"] = ("معرف المستند المصدر", "Source Document ID"),
        ["source_line_id"] = ("معرف البند المصدر", "Source Line ID"),
        ["source_material_kind"] = ("نوع مادة المصدر", "Source Material Kind"),
        ["source_material_version"] = ("إصدار مادة المصدر", "Source Material Version"),
        ["source_tracking_type"] = ("نوع تتبع المصدر", "Source Tracking Type"),
        ["started_at_utc"] = ("وقت البدء", "Started At (UTC)"),
        ["subject_id"] = ("معرف الموضوع", "Subject ID"),
        ["subject_type"] = ("نوع الموضوع", "Subject Type"),
        ["supplier_invoice_ref"] = ("مرجع فاتورة المورد", "Supplier Invoice Ref"),
        ["supplier_party_id"] = ("معرف جهة المورد", "Supplier Party ID"),
        ["supplier_ref"] = ("مرجع المورد", "Supplier Ref"),
        ["symbol"] = ("الرمز", "Symbol"),
        ["timestamp_utc"] = ("وقت الحدث", "Timestamp (UTC)"),
        ["to_base_unit_id"] = ("معرف وحدة الأساس المحولة", "To Base Unit ID"),
        ["to_holder_id"] = ("معرف الحائز الجديد", "To Holder ID"),
        ["to_holder_type"] = ("نوع الحائز الجديد", "To Holder Type"),
        ["to_status"] = ("الحالة الجديدة", "To Status"),
        ["to_utc"] = ("وقت النهاية", "To (UTC)"),
        ["tracking_type"] = ("نوع التتبع", "Tracking Type"),
        ["unit_id"] = ("معرف الوحدة", "Unit ID"),
        ["unit_index"] = ("ترتيب الوحدة", "Unit Index"),
        ["unit_price"] = ("سعر الوحدة", "Unit Price"),
        ["unit_type"] = ("نوع الوحدة", "Unit Type"),
        ["uploaded_at_utc"] = ("وقت الرفع", "Uploaded At (UTC)"),
        ["uploaded_by"] = ("معرف من قام بالرفع", "Uploaded By"),
        ["user_id"] = ("معرف المستخدم", "User ID"),
        ["username"] = ("اسم المستخدم", "Username"),
        ["variance_reason"] = ("سبب الفروقات", "Variance Reason"),
        ["warehouse_type"] = ("نوع المستودع", "Warehouse Type"),
        ["warranty_expiry"] = ("تاريخ انتهاء الضمان", "Warranty Expiry")
    };

    public bool IsRedactedField(string entityType, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(fieldName))
        {
            return false;
        }

        return AuditSensitiveDataPolicy.IsSensitive(fieldName);
    }

    public string? GetRedactionReason(string entityType, string fieldName)
    {
        return AuditSensitiveDataPolicy.GetReason(fieldName);
    }

    public AuditLogEntryResponse RedactEntry(string entityType, AuditLogEntryResponse entry)
    {
        bool isRedacted = IsRedactedField(entityType, entry.FieldName);
        string? redactionReason = isRedacted ? GetRedactionReason(entityType, entry.FieldName) : null;

        string? oldValue = isRedacted ? null : entry.OldValue;
        string? newValue = isRedacted ? null : entry.NewValue;

        string fieldDisplayAr = GetFieldDisplayAr(entityType, entry.FieldName);
        string fieldDisplayEn = GetFieldDisplayEn(entityType, entry.FieldName);

        return entry with
        {
            OldValue = oldValue,
            NewValue = newValue,
            IsRedacted = isRedacted,
            RedactionReason = redactionReason,
            FieldDisplayAr = fieldDisplayAr,
            FieldDisplayEn = fieldDisplayEn
        };
    }

    public IReadOnlyList<AuditLogEntryResponse> RedactEntries(string entityType, IReadOnlyList<AuditLogEntryResponse> entries)
    {
        if (entries is null || entries.Count == 0)
        {
            return Array.Empty<AuditLogEntryResponse>();
        }

        return entries.Select(entry => RedactEntry(entityType, entry)).ToList();
    }

    public bool IsSummaryRedacted(string? summary) =>
        AuditSensitiveDataPolicy.ContainsSensitiveJsonProperty(summary);

    public string GetActionDisplayAr(string action) =>
        ActionLabels.TryGetValue(action, out (string Ar, string En) label) ? label.Ar : action;

    public string GetActionDisplayEn(string action) =>
        ActionLabels.TryGetValue(action, out (string Ar, string En) label) ? label.En : action;

    public string GetEntityTypeDisplayAr(string entityType) =>
        EntityTypeLabels.TryGetValue(entityType, out (string Ar, string En) label) ? label.Ar : entityType;

    public string GetEntityTypeDisplayEn(string entityType) =>
        EntityTypeLabels.TryGetValue(entityType, out (string Ar, string En) label) ? label.En : entityType;

    public string GetFieldDisplayAr(string entityType, string fieldName) =>
        FieldLabels.TryGetValue(fieldName, out (string Ar, string En) label) ? label.Ar : fieldName;

    public string GetFieldDisplayEn(string entityType, string fieldName) =>
        FieldLabels.TryGetValue(fieldName, out (string Ar, string En) label) ? label.En : fieldName;
}
