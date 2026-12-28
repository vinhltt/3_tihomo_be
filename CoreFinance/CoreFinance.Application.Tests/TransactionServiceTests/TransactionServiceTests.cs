using System.Linq.Expressions;
using AutoMapper;
using CoreFinance.Application.Services;
using CoreFinance.Application.Tests.Helpers;
using CoreFinance.Application.Validators;
using CoreFinance.Domain.BaseRepositories;
using CoreFinance.Domain.Entities;
using CoreFinance.Domain.UnitOfWorks;
using Microsoft.Extensions.Logging;
using MockQueryable;
using Moq;

namespace CoreFinance.Application.Tests.TransactionServiceTests;

/// <summary>
///     Base partial class for TransactionService test classes, providing shared setup like the AutoMapper instance. (EN)
///     <br />
///     Lớp partial cơ sở cho các lớp kiểm thử TransactionService, cung cấp các thiết lập chung như thể hiện AutoMapper.
///     (VI)
/// </summary>
public partial class TransactionServiceTests
{
    private readonly IMapper _mapper = TestHelpers.CreateMapper();

    /// <summary>
    ///     Builds a <see cref="TransactionService" /> wired with the real validators and write guard. The current owner
    ///     owns every account that is locked, and no account has an InitDate. (EN)<br />
    ///     Dựng <see cref="TransactionService" /> với validator và write guard thật. Owner hiện tại sở hữu mọi account được
    ///     khóa, và không account nào có InitDate. (VI)
    /// </summary>
    private static TransactionService CreateService(IMapper mapper, IUnitOfWork unitOfWork,
        ILogger<TransactionService> logger)
    {
        OwnEveryLockedAccount(Mock.Get(unitOfWork));
        return new TransactionService(mapper, unitOfWork, logger, new CreateTransactionRequestValidator(),
            new UpdateTransactionRequestValidator(), new TransactionWriteGuard(unitOfWork));
    }

    // The method tests are not about ownership, so the guard's reads are satisfied here: an account exists once it
    // is locked. Calls a test did not set up (a transaction, the No lookup) answer with an empty stand-in.
    private static void OwnEveryLockedAccount(Mock<IUnitOfWork> unitOfWork)
    {
        unitOfWork.DefaultValue = DefaultValue.Mock;
        var accounts = new List<Account>();
        unitOfWork.Setup(u => u.AcquireOwnerResourceLockAsync("account", It.IsAny<Guid>(), It.IsAny<TimeSpan>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, Guid, TimeSpan, CancellationToken>((_, id, _, _) => accounts.Add(new Account { Id = id }))
            .Returns(Task.CompletedTask);

        var accountRepository = new Mock<IBaseRepository<Account, Guid>>();
        accountRepository.Setup(r => r.GetNoTrackingEntities(It.IsAny<Expression<Func<Account, object>>[]>()))
            .Returns(() => accounts.BuildMock());
        accountRepository.Setup(r => r.GetByIdNoTrackingAsync(It.IsAny<Guid>(),
                It.IsAny<Expression<Func<Account, object>>[]>()))
            .ReturnsAsync((Guid id, Expression<Func<Account, object>>[] _) => new Account { Id = id });
        unitOfWork.Setup(u => u.Repository<Account, Guid>()).Returns(accountRepository.Object);

        if (unitOfWork.Object.Repository<Transaction, Guid>() is { } transactionRepository)
            Mock.Get(transactionRepository).DefaultValueProvider = new EmptyTransactionQueries();
        unitOfWork.Invocations.Clear();
    }

    // Moq's own empty IQueryable cannot run async queries; explicit setups still win over this.
    private sealed class EmptyTransactionQueries : LookupOrFallbackDefaultValueProvider
    {
        public EmptyTransactionQueries() =>
            // Moq looks factories up by the open generic type; every query of this repository is over Transaction.
            Register(typeof(IQueryable<>), (_, _) => new List<Transaction>().BuildMock());
    }
}
