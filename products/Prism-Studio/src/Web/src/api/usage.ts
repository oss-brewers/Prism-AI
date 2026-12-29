// The Operate module's usage answers (T11.3) as the client's types have them: the generated schema types a 64-bit count as text or a number;
// the screens take numbers. A cost is a decimal string and an unknown one stays null, never zero; the part that had a price is said apart.
import type { components } from './schema.gen';
import type { UsagePoint, UsageSum } from './pending';

type Schemas = components['schemas'];

export function asUsageSum(v: Schemas['UsageSumView']): UsageSum {
  return {
    key: v.key, label: v.label, cost: v.cost ?? null, pricedCost: v.pricedCost ?? null,
    inputTokens: Number(v.inputTokens ?? 0), outputTokens: Number(v.outputTokens ?? 0), calls: Number(v.calls ?? 0), unpricedCalls: Number(v.unpricedCalls ?? 0),
  };
}

export function asUsagePoint(v: Schemas['UsageSumView']): UsagePoint {
  return {
    day: v.day ?? v.key, cost: v.pricedCost ?? v.cost ?? null, currency: v.currency ?? 'USD',
    inputTokens: Number(v.inputTokens ?? 0), outputTokens: Number(v.outputTokens ?? 0), unpricedCalls: Number(v.unpricedCalls ?? 0),
  };
}

export function asUsageSums(s: Schemas['UsageSumsView']): { currency: string; rows: UsageSum[]; total: UsageSum } {
  return { currency: s.currency, rows: s.rows.map(asUsageSum), total: asUsageSum(s.total) };
}
