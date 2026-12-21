/**
 * The webhook form uses these examples as JSON starting points. URL hints contain no live credentials.
 *
 * @see https://docs.ntfy.sh/publish/#publish-as-json
 * @see https://gotify.net/api-docs
 * @see https://docs.discord.com/developers/resources/webhook#execute-webhook
 * @see https://docs.slack.dev/messaging/sending-messages-using-incoming-webhooks/
 */
export const NOTIFICATION_WEBHOOK_PRESETS = [
  {
    name: 'ntfy',
    urlHint: 'https://ntfy.example.com/',
    instructions: 'Replace ninlil-alerts with your topic. Use Bearer authentication if required.',
    template: {
      topic: 'ninlil-alerts',
      title: '{{eventType}}',
      message: '{{server.hostName}} at {{occurredAtUtc}}',
    },
  },
  {
    name: 'Gotify',
    urlHint: 'https://gotify.example.com/message',
    instructions: 'Set Bearer authentication and enter your application token.',
    template: { title: '{{eventType}}', message: '{{server.hostName}} at {{occurredAtUtc}}' },
  },
  {
    name: 'Discord',
    urlHint: 'Paste the webhook URL from Discord',
    instructions: 'Use the full URL provided by the service.',
    template: {
      content: '{{eventType}} on {{server.hostName}} at {{occurredAtUtc}}',
      allowed_mentions: { parse: [] },
    },
  },
  {
    name: 'Slack',
    urlHint: 'Paste the incoming webhook URL from Slack',
    instructions: 'Use the full URL provided by the service.',
    template: { text: '{{eventType}} on {{server.hostName}} at {{occurredAtUtc}}' },
  },
] as const;
