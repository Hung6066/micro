import {
  HisHopeFacilityDto,
  HisHopeMaterialDto,
  HisHopeProductDto,
  HisHopeStorageLocationDto,
  HisHopeSupplierDto,
  HisHopeUomDto,
  HisHopeWarehouseDto,
} from "@his-hope/frontend-foundation/contracts";

/**
 * International codes the Manufacturing API returns on master data (GS1 GTIN/GLN, Vietnam HS code,
 * UN/ECE Rec 20 unit code). Kept here, on top of the foundation DTOs, until the shared contracts
 * carry them. All are optional: rows created before the codes existed have none.
 */
export interface OperatorProductDto extends HisHopeProductDto { gtin?: string | null; hsCode?: string | null; }
export interface OperatorMaterialDto extends HisHopeMaterialDto { gtin?: string | null; hsCode?: string | null; }
export interface OperatorUomDto extends HisHopeUomDto { uneceCode?: string | null; }
export interface OperatorFacilityDto extends HisHopeFacilityDto { gln?: string | null; }
export interface OperatorWarehouseDto extends HisHopeWarehouseDto { gln?: string | null; }
export interface OperatorStorageLocationDto extends HisHopeStorageLocationDto { gln?: string | null; }
export interface OperatorSupplierDto extends HisHopeSupplierDto { gln?: string | null; }

/** GET/PUT /gs1/settings: the tenant's GS1 company prefix and company GLN. */
export interface Gs1SettingsDto { tenantKey: string; companyPrefix: string | null; companyGln: string | null; updatedAt: string | null; updatedBy: string | null; }

/** GET /gs1/gtin-suggestion: the next free GTIN-13 under the company prefix. */
export interface Gs1GtinSuggestionDto { gtin: string; companyPrefix: string; itemReference: string; usedCount: number; capacity: number; }

/** A code from a reference list (UN/ECE Rec 20 units, ISO 3166-1 countries, ISO 4217 currencies). */
export interface ReferenceCodeDto { code: string; name: string; }
