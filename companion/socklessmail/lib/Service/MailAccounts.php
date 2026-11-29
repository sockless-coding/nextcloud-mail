<?php

declare(strict_types=1);

// SPDX-License-Identifier: MIT

namespace OCA\SocklessMail\Service;

use OCP\App\IAppManager;
use OCP\IDBConnection;
use OCP\Security\ICrypto;
use Psr\Log\LoggerInterface;

/**
 * The accounts a user has in Nextcloud Mail (app id `mail`), read from its `mail_accounts` table,
 * for Sockless Mail to import. Nothing here writes to Mail.
 *
 * Mail encrypts the stored passwords with ICrypto (Nextcloud's secret), so only code inside
 * Nextcloud can read them: that is why the import goes through this app.
 */
class MailAccounts {
	public const MAIL_APP_ID = 'mail';
	private const TABLE = 'mail_accounts';

	public function __construct(
		private readonly IDBConnection $db,
		private readonly ICrypto $crypto,
		private readonly IAppManager $appManager,
		private readonly LoggerInterface $logger,
	) {
	}

	/** Whether Nextcloud Mail is installed (its table exists, even while the app is disabled). */
	public function isAvailable(): bool {
		return $this->appManager->isInstalled(self::MAIL_APP_ID) && $this->db->tableExists(self::TABLE);
	}

	/**
	 * The user's accounts without any secret: server settings, login names, and whether a
	 * password is stored.
	 *
	 * @return list<array<string, mixed>>
	 */
	public function list(string $userId): array {
		$rows = $this->rows($userId);
		usort($rows, static fn (array $a, array $b) => [(int)($a['order'] ?? 0), (int)$a['id']] <=> [(int)($b['order'] ?? 0), (int)$b['id']]);
		return array_map(fn (array $row) => $this->describe($row), $rows);
	}

	/**
	 * The decrypted passwords of one of the user's accounts; null when it is not theirs. A
	 * password that is not stored, or cannot be decrypted, is null.
	 *
	 * @return array{id: int, imapPassword: ?string, smtpPassword: ?string}|null
	 */
	public function credentials(string $userId, int $id): ?array {
		foreach ($this->rows($userId, $id) as $row) {
			return [
				'id' => (int)$row['id'],
				'imapPassword' => $this->decrypt($row['inbound_password'] ?? null, (int)$row['id']),
				'smtpPassword' => $this->decrypt($row['outbound_password'] ?? null, (int)$row['id']),
			];
		}
		return null;
	}

	/** @return list<array<string, mixed>> */
	private function rows(string $userId, ?int $id = null): array {
		$query = $this->db->getQueryBuilder();
		$query->select('*')
			->from(self::TABLE)
			->where($query->expr()->eq('user_id', $query->createNamedParameter($userId)));
		if ($id !== null) {
			$query->andWhere($query->expr()->eq('id', $query->createNamedParameter($id, \OCP\DB\QueryBuilder\IQueryBuilder::PARAM_INT)));
		}
		$result = $query->executeQuery();
		$rows = $result->fetchAll();
		$result->closeCursor();
		return $rows;
	}

	/** @param array<string, mixed> $row */
	private function describe(array $row): array {
		$smtpHost = $row['outbound_host'] ?? null;
		return [
			'id' => (int)$row['id'],
			// In Mail, the account's name is the sender name shown to recipients.
			'name' => $row['name'] ?? null,
			'email' => (string)$row['email'],
			'authMethod' => $row['auth_method'] ?? 'password',
			// Older Mail versions have no protocol column: every account is IMAP there.
			'protocol' => $row['protocol'] ?? 'imap',
			'provisioned' => ($row['provisioning_id'] ?? null) !== null,
			'imap' => [
				'host' => (string)$row['inbound_host'],
				'port' => (int)$row['inbound_port'],
				'sslMode' => (string)$row['inbound_ssl_mode'],
				'user' => (string)$row['inbound_user'],
				'hasPassword' => !empty($row['inbound_password']),
			],
			'smtp' => $smtpHost === null || $smtpHost === '' ? null : [
				'host' => (string)$smtpHost,
				'port' => (int)$row['outbound_port'],
				'sslMode' => (string)$row['outbound_ssl_mode'],
				'user' => $row['outbound_user'] ?? null,
				'hasPassword' => !empty($row['outbound_password']),
			],
		];
	}

	private function decrypt(?string $encrypted, int $id): ?string {
		if ($encrypted === null || $encrypted === '') {
			return null;
		}
		try {
			return $this->crypto->decrypt($encrypted);
		} catch (\Exception $e) {
			// Mail cannot use it either (its secret changed, or the value is damaged).
			$this->logger->warning('A stored password of Nextcloud Mail account ' . $id . ' cannot be decrypted', ['exception' => $e]);
			return null;
		}
	}
}
