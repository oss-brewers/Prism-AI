/** The message of a field, set only when there is one: an empty message would still mark the field invalid. */
export function validation(message: string | undefined): { validationMessage?: string } {
  return message ? { validationMessage: message } : {};
}
