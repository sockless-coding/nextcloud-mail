<?php

declare(strict_types=1);

// SPDX-License-Identifier: MIT

namespace OCA\SocklessMail\Controller;

use OCA\SocklessMail\AppInfo\Application;
use OCA\SocklessMail\Service\ExApp;
use OCA\SocklessMail\Service\MailAccounts;
use OCP\AppFramework\Http;
use OCP\AppFramework\Http\Attribute\ApiRoute;
use OCP\AppFramework\Http\Attribute\NoAdminRequired;
use OCP\AppFramework\Http\DataResponse;
use OCP\AppFramework\OCSController;
use OCP\IRequest;
use OCP\ISession;
use OCP\IUserSession;
use Psr\Log\LoggerInterface;

/**
 * The calling user's Nextcloud Mail accounts, for Sockless Mail's import.
 *
 * Only the Sockless Mail External App may call this, as the user (AppAPI authentication):
 * Nextcloud's login validates the ExApp's secret for the EX-APP-ID header and then marks the
 * session with `app_api` (AppAPIService::finalizeRequestToNC). A browser session, an app
 * password or another ExApp gets 403, so decrypted passwords never reach a browser.
 */
class MailAccountsController extends OCSController {
	public function __construct(
		IRequest $request,
		private readonly ISession $session,
		private readonly IUserSession $userSession,
		private readonly MailAccounts $mailAccounts,
		private readonly LoggerInterface $logger,
	) {
		parent::__construct(Application::APP_ID, $request);
	}

	/** Whether Nextcloud Mail is there, and the user's accounts in it without secrets. */
	#[NoAdminRequired]
	#[ApiRoute(verb: 'GET', url: '/api/v1/mail-accounts')]
	public function index(): DataResponse {
		$userId = $this->callingUser();
		if ($userId === null) {
			return new DataResponse(['message' => 'Only Sockless Mail may read Mail accounts.'], Http::STATUS_FORBIDDEN);
		}
		if (!$this->mailAccounts->isAvailable()) {
			return new DataResponse(['mailInstalled' => false, 'accounts' => []]);
		}
		return new DataResponse(['mailInstalled' => true, 'accounts' => $this->mailAccounts->list($userId)]);
	}

	/** The decrypted passwords of one account, read when it is imported. */
	#[NoAdminRequired]
	#[ApiRoute(verb: 'GET', url: '/api/v1/mail-accounts/{id}/credentials', requirements: ['id' => '\d+'])]
	public function credentials(int $id): DataResponse {
		$userId = $this->callingUser();
		if ($userId === null) {
			return new DataResponse(['message' => 'Only Sockless Mail may read Mail accounts.'], Http::STATUS_FORBIDDEN);
		}
		$credentials = $this->mailAccounts->isAvailable() ? $this->mailAccounts->credentials($userId, $id) : null;
		if ($credentials === null) {
			return new DataResponse(['message' => 'No such account.'], Http::STATUS_NOT_FOUND);
		}
		$this->logger->info('Sockless Mail read the passwords of Nextcloud Mail account ' . $id . ' to import it', ['app' => Application::APP_ID]);
		return new DataResponse($credentials);
	}

	/** The user this request acts for, when it comes from the Sockless Mail ExApp; otherwise null. */
	private function callingUser(): ?string {
		$fromExApp = $this->session->get('app_api') === true
			&& $this->request->getHeader('EX-APP-ID') === ExApp::APP_ID
			&& $this->request->getHeader('AUTHORIZATION-APP-API') !== '';
		$user = $this->userSession->getUser();
		return $fromExApp && $user !== null ? $user->getUID() : null;
	}
}
