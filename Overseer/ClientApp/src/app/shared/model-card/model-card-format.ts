import { formatServiceTier, showReasoningBadge } from '../../utils/model-badge-format.util';

/** The fields a model card reads; `SystemAiConfigDto` and `UserAiModel` both satisfy it. */
export interface ModelCardModel {
  thinkingLevel?: string | null;
  reasoningMode?: string | null;
  reasoningSummary?: string | null;
  serviceTier?: string | null;
  maxInputTokens?: number | null;
  maxOutputTokens?: number | null;
  pricingMode?: string | null;
  pricingSource?: string | null;
  inputPricePerMillion?: number | null;
  outputPricePerMillion?: number | null;
  cachedInputPricePerMillion?: number | null;
  effectiveInputPricePerMillion?: number | null;
  effectiveOutputPricePerMillion?: number | null;
  effectiveCachedInputPricePerMillion?: number | null;
  effectiveLongContextThresholdTokens?: number | null;
  effectiveLongContextInputPricePerMillion?: number | null;
  effectiveLongContextOutputPricePerMillion?: number | null;
  pricingScheduledChangeFrom?: string | null;
  pricingScheduledChangeInputPricePerMillion?: number | null;
  pricingScheduledChangeOutputPricePerMillion?: number | null;
  pricingScheduledChangeCachedInputPricePerMillion?: number | null;
  pricingScheduledChangeCacheWritePricePerMillion?: number | null;
  pricingScheduledChangeServiceTierMultipliers?: { [tier: string]: number } | null;
  pricingScheduledChangeNote?: string | null;
  pricingScheduleElapsed?: boolean | null;
}

/** A requested reasoning summary, title-cased; empty when none is set. */
export function formatReasoningSummary(level: string | null | undefined): string {
  if (!level) return '';
  return level.charAt(0).toUpperCase() + level.slice(1);
}

/** Whether the card's *Model settings* row has a badge to show. */
export function hasSettingsBadges(model: ModelCardModel): boolean {
  return !!model.thinkingLevel || showReasoningBadge(model.reasoningMode) || !!model.reasoningSummary || !!model.serviceTier;
}

function formatRate(value: number): string {
  const formatted = new Intl.NumberFormat('en-US', {
    minimumFractionDigits: 2,
    maximumFractionDigits: 6
  }).format(value);
  return `$${formatted}`;
}

/**
 * The price per 1M tokens, as `$4.00 in · $20.00 out · $0.20 cached`: the effective price, else the
 * custom price of a custom-priced model. Empty when the input or output price is unknown.
 */
export function formatCardPrice(model: ModelCardModel): string {
  const custom = model.pricingMode === 'custom';
  const input = model.effectiveInputPricePerMillion ?? (custom ? model.inputPricePerMillion : null);
  const output = model.effectiveOutputPricePerMillion ?? (custom ? model.outputPricePerMillion : null);
  const cached = model.effectiveCachedInputPricePerMillion ?? (custom ? model.cachedInputPricePerMillion : null);

  if (input == null || output == null) {
    return '';
  }

  const parts = [`${formatRate(input)} in`, `${formatRate(output)} out`];
  if (cached != null) {
    parts.push(`${formatRate(cached)} cached`);
  }
  return parts.join(' · ');
}

/**
 * The model's long-prompt rate card, shown beside the base price. Empty for a flat-rate model — which
 * is every Anthropic model except Claude Haiku 5.5, every Gemini Flash model, and every custom price
 * override.
 */
export function formatLongContextPrice(model: ModelCardModel): string {
  const threshold = model.effectiveLongContextThresholdTokens;
  const input = model.effectiveLongContextInputPricePerMillion;
  const output = model.effectiveLongContextOutputPricePerMillion;
  if (threshold == null || input == null || output == null) {
    return '';
  }
  const tokens = new Intl.NumberFormat('en-US').format(threshold);
  return `Prompts over ${tokens} tokens: ${formatRate(input)} in / ${formatRate(output)} out per 1M`;
}

function formatMultiplier(value: number): string {
  return `${new Intl.NumberFormat('en-US', { maximumFractionDigits: 1 }).format(value)}×`;
}

/** The scheduled multiplier of the card's own service tier, or null when the schedule leaves it alone. */
function scheduledTierMultiplier(model: ModelCardModel): number | null {
  const tier = model.serviceTier?.toLowerCase();
  const map = model.pricingScheduledChangeServiceTierMultipliers;
  if (!tier || !map) return null;
  const key = Object.keys(map).find(k => k.toLowerCase() === tier);
  return key != null ? map[key] : null;
}

/**
 * A quiet note about an announced future price change, or — once its date has passed — the advisory
 * that the base rates already carry it. The cost is correct either way; the advisory exists so the
 * catalog does not silently turn into a changelog of elapsed schedules.
 *
 * Before the date the note names the new rates — input and output, cache rates, or both — when the
 * schedule changes them, and the new multiplier of the card's own service tier when the schedule
 * changes that. A schedule that touches neither — a tier the card does not use, or the long-context
 * card alone — gives no note.
 */
export function formatPricingSchedule(model: ModelCardModel): string {
  if (model.pricingScheduleElapsed) {
    return 'A scheduled price change is in effect — fold it into the base rates and re-verify.';
  }
  const date = model.pricingScheduledChangeFrom;
  if (!date) {
    return '';
  }

  const parts: string[] = [];
  const input = model.pricingScheduledChangeInputPricePerMillion;
  const output = model.pricingScheduledChangeOutputPricePerMillion;
  const cached = model.pricingScheduledChangeCachedInputPricePerMillion;
  const write = model.pricingScheduledChangeCacheWritePricePerMillion;
  if (input != null && output != null) {
    let rates = `${formatRate(input)} in / ${formatRate(output)} out`;
    if (cached != null) {
      rates += ` / ${formatRate(cached)} cached`;
    }
    if (write != null) {
      rates += ` / ${formatRate(write)} cache writes`;
    }
    parts.push(`Price changes to ${rates} per 1M on ${date}.`);
  } else if (cached != null && write != null) {
    parts.push(`Cached input changes to ${formatRate(cached)} and cache writes to ${formatRate(write)} per 1M on ${date}.`);
  } else if (cached != null) {
    parts.push(`Cached input changes to ${formatRate(cached)} per 1M on ${date}.`);
  } else if (write != null) {
    parts.push(`Cache writes change to ${formatRate(write)} per 1M on ${date}.`);
  }

  const multiplier = scheduledTierMultiplier(model);
  if (multiplier != null) {
    parts.push(`${formatServiceTier(model.serviceTier)} pricing changes to ${formatMultiplier(multiplier)} Standard on ${date}.`);
  }

  if (parts.length === 0) {
    return '';
  }
  if (model.pricingScheduledChangeNote) {
    parts.push(model.pricingScheduledChangeNote);
  }
  return parts.join(' ');
}

/** Where the price comes from: the model's own custom price, or the model catalog. */
export function pricingBadge(model: ModelCardModel): 'Custom' | 'Catalog' {
  return (model.pricingSource === 'custom' || model.pricingMode === 'custom') ? 'Custom' : 'Catalog';
}

/** Whether the card's facts strip has anything to show. */
export function hasCardFacts(model: ModelCardModel): boolean {
  return !!model.maxInputTokens
    || !!model.maxOutputTokens
    || !!formatCardPrice(model)
    || !!formatLongContextPrice(model)
    || !!formatPricingSchedule(model);
}
