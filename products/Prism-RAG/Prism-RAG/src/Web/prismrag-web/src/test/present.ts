/** The value, which a test expects to be there: a missing one fails the test where it is read. */
export function present<T>(value: T | null | undefined, what = 'value'): T {
  if (value === null || value === undefined) {
    throw new Error(`The test expected a ${what}, and there is none.`);
  }

  return value;
}
