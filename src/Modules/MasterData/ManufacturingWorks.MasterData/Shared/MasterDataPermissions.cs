using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ManufacturingWorks.MasterData;

internal static class MasterDataPermissions
{
    internal const string ItemRead = "masterdata.item.read";
    internal const string ItemManage = "masterdata.item.manage";
    internal const string UomManage = "masterdata.uom.manage";
    internal const string CategoryManage = "masterdata.category.manage";
    internal const string PartnerRead = "masterdata.partner.read";
    internal const string PartnerManage = "masterdata.partner.manage";
    internal const string PaymentTermManage = "masterdata.payment-term.manage";
    internal const string PaymentTermRead = "masterdata.payment-term.read";
}

